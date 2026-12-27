using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analyzers;

internal static partial class GuardedStepUse
{
    private static void RegisterConversions(CompilationStartAnalysisContext start, KnownTypeSymbols symbols)
    {
        var runnable = symbols.FindRunnableStepTypes();
        start.RegisterOperationAction(context => CheckConversion(context, symbols, runnable), OperationKind.Conversion);
        start.RegisterOperationAction(context => CheckSpread(context, symbols, runnable), OperationKind.Spread);
        start.RegisterOperationAction(context => CheckLoop(context, symbols, runnable), OperationKind.Loop);
        start.RegisterOperationAction(
            context => CheckDeconstruction(context, symbols, runnable),
            OperationKind.DeconstructionAssignment);
        start.RegisterOperationAction(
            context => CheckPattern(context, symbols, runnable),
            OperationKind.DeclarationPattern,
            OperationKind.RecursivePattern);
    }

    private static bool IsRunnable(ITypeSymbol? type, ImmutableArray<INamedTypeSymbol> runnable)
        => type?.TypeKind == TypeKind.Interface && type.IsDefinition(runnable);

    private static void CheckConversion(
        OperationAnalysisContext context,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        var conversion = (IConversionOperation)context.Operation;
        var operand = conversion.Operand;
        if (IsRunnable(conversion.Type, runnable))
        {
            Check(context, operand.Type, operand.Syntax, operand, symbols, direct: false);
        }
        else if (UnwrapNullable(conversion.Type) is INamedTypeSymbol { IsTupleType: true } target)
        {
            CheckTupleBoundary(context, operand, target, symbols, runnable);
        }
    }

    private static void CheckDeconstruction(
        OperationAnalysisContext context,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        var assignment = (IDeconstructionAssignmentOperation)context.Operation;
        if (assignment.Target.Type is INamedTypeSymbol { IsTupleType: true } target)
        {
            CheckTupleBoundary(context, assignment.Value, target, symbols, runnable);
        }
    }

    private static void CheckTupleBoundary(
        OperationAnalysisContext context,
        IOperation value,
        INamedTypeSymbol target,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        if (value.Type is INamedTypeSymbol { IsTupleType: true } source
            && HasRunnableElement(target, runnable))
        {
            CheckTuple(context, source, target, value.Syntax, value, symbols, runnable);
        }
    }

    private static bool HasRunnableElement(INamedTypeSymbol tuple, ImmutableArray<INamedTypeSymbol> runnable)
    {
        foreach (var element in tuple.TupleElements)
        {
            if (IsRunnable(element.Type, runnable)
                || element.Type is INamedTypeSymbol { IsTupleType: true } nested
                    && HasRunnableElement(nested, runnable))
            {
                return true;
            }
        }
        return false;
    }

    private static void CheckTuple(
        OperationAnalysisContext context,
        INamedTypeSymbol source,
        INamedTypeSymbol target,
        SyntaxNode site,
        IOperation? value,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        if (source.TupleElements.Length != target.TupleElements.Length
            || SymbolEqualityComparer.Default.Equals(source, target))
        {
            return;
        }

        while (value is ILocalReferenceOperation local)
        {
            value = ReadLocalInitializer(context, local);
        }

        var tuple = value as ITupleOperation;
        for (var i = 0; i < target.TupleElements.Length; i++)
        {
            var from = source.TupleElements[i].Type;
            var to = target.TupleElements[i].Type;
            var element = tuple?.Elements[i];
            if (IsRunnable(to, runnable))
            {
                Check(context, from, site, element, symbols, direct: false);
            }
            else if (from is INamedTypeSymbol { IsTupleType: true } innerSource
                && to is INamedTypeSymbol { IsTupleType: true } innerTarget)
            {
                CheckTuple(context, innerSource, innerTarget, site, element, symbols, runnable);
            }
        }
    }

    private static void CheckSpread(
        OperationAnalysisContext context,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        var spread = (ISpreadOperation)context.Operation;
        if (spread.ElementType is INamedTypeSymbol { TypeKind: TypeKind.Struct or TypeKind.Class } source
            && spread.ElementConversion is { Exists: true, IsIdentity: false, IsUserDefined: false }
            && spread.Parent is ICollectionExpressionOperation collection
            && IsRunnable(SpreadTarget(context.Compilation, collection), runnable))
        {
            CheckElements(context, source, spread.Operand, symbols);
        }
    }

    private static ITypeSymbol? SpreadTarget(Compilation compilation, ICollectionExpressionOperation collection)
    {
        if (collection.Type is IArrayTypeSymbol array)
        {
            return array.ElementType;
        }

        if (collection.ConstructMethod is { IsStatic: true } builder
            && builder.Parameters.LastOrDefault()?.Type is INamedTypeSymbol { TypeArguments.Length: 1 } span)
        {
            // C# requires a ReadOnlySpan<T> as the builder method's last parameter.
            return span.TypeArguments[0];
        }

        if (collection.Type is not INamedTypeSymbol { TypeArguments.Length: 1 } type)
        {
            return null;
        }

        var standard = type.Name switch
        {
            "List" => "System.Collections.Generic.List`1",
            "HashSet" => "System.Collections.Generic.HashSet`1",
            "Span" => "System.Span`1",
            "ReadOnlySpan" => "System.ReadOnlySpan`1",
            _ => null
        };
        return
            type.OriginalDefinition.SpecialType
                is SpecialType.System_Collections_Generic_IEnumerable_T
                    or SpecialType.System_Collections_Generic_ICollection_T
                    or SpecialType.System_Collections_Generic_IList_T
                    or SpecialType.System_Collections_Generic_IReadOnlyCollection_T
                    or SpecialType.System_Collections_Generic_IReadOnlyList_T
            || standard is not null
                && SymbolEqualityComparer.Default.Equals(
                    type.OriginalDefinition,
                    compilation.GetTypeByMetadataName(standard))
            ? type.TypeArguments[0]
            : null;
    }

    private static void CheckLoop(
        OperationAnalysisContext context,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        if (context.Operation is not IForEachLoopOperation loop
            || loop.Syntax is not ForEachStatementSyntax syntax
            || loop.LoopControlVariable is not IVariableDeclaratorOperation variable
            || !IsRunnable(variable.Symbol.Type, runnable)
            || loop.SemanticModel.GetForEachStatementInfo(syntax)
                is not { ElementType: INamedTypeSymbol source, ElementConversion.IsUserDefined: false })
        {
            return;
        }

        var collection = loop.Collection;
        if (collection is IConversionOperation { IsImplicit: true } conversion)
        {
            collection = conversion.Operand;
        }
        CheckElements(context, source, collection, symbols);
    }

    private static void CheckElements(
        OperationAnalysisContext context,
        INamedTypeSymbol step,
        IOperation collection,
        KnownTypeSymbols symbols)
    {
        if (UnwrapNullable(step) is not INamedTypeSymbol type
            || !type.HasAttribute(symbols.StepAttribute))
        {
            return;
        }

        if (collection is IArrayCreationOperation { Initializer: { } initializer })
        {
            foreach (var item in initializer.ElementValues)
            {
                Check(context, type, item.Syntax, item, symbols, direct: false);
            }
        }
        else
        {
            Check(context, type, collection.Syntax, value: null, symbols, direct: false);
        }
    }

    private static void CheckPattern(
        OperationAnalysisContext context,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        var pattern = (IPatternOperation)context.Operation;
        var target = pattern switch
        {
            IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol local } => local.Type,
            IRecursivePatternOperation { DeclaredSymbol: ILocalSymbol local } => local.Type,
            _ => null
        };
        if (!IsRunnable(target, runnable))
        {
            return;
        }

        var owner = pattern.Parent;
        while (owner is IBinaryPatternOperation or INegatedPatternOperation)
        {
            owner = owner.Parent;
        }
        var value = owner switch
        {
            IIsPatternOperation test => test.Value,
            ISwitchExpressionArmOperation { Parent: ISwitchExpressionOperation match } => match.Value,
            IPatternCaseClauseOperation { Parent.Parent: ISwitchOperation match } => match.Value,
            _ => null
        };
        if (value is not null)
        {
            Check(context, value.Type, value.Syntax, value, symbols, direct: false);
        }
    }
}
