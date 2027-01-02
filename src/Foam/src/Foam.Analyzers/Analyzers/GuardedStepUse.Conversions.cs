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
    public static bool HasGuardedConversion(
        SemanticModel model,
        ExpressionSyntax expression,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (IsCompositionExecute(model, expression, symbols, cancellationToken)
            || OperationBinding.Read(model, expression, cancellationToken) is not { } operation)
        {
            return false;
        }

        var runnable = symbols.FindRunnableStepTypes();
        foreach (var part in operation.DescendantsAndSelf())
        {
            var value = ReadRunnableOperand(part, runnable);
            if (value is null or IThrowOperation or IConversionOperation { Operand: IThrowOperation }
                || UnwrapNullable(value.Type) is not INamedTypeSymbol step
                || StepRequirement.Read(step, model.Compilation, symbols, cancellationToken) is not { } missing)
            {
                continue;
            }

            if (model.GetEnclosingSymbol(expression.SpanStart, cancellationToken) is { } owner
                && !IsInCompositionType(owner, symbols))
            {
                RemoveAssumed(value, missing, symbols, cancellationToken);
            }
            if (missing.Count > 0)
            {
                return true;
            }
        }
        return false;
    }

    private static void RegisterConversions(
        CompilationStartAnalysisContext start,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        start.RegisterOperationAction(context => CheckConversion(context, symbols, runnable), OperationKind.Conversion);
        start.RegisterOperationAction(context => CheckCoalesce(context, symbols, runnable), OperationKind.Coalesce);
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
        if (ReadRunnableOperand(conversion, runnable) is { } operand)
        {
            CheckRunnableValue(context, operand, symbols, direct: false);
        }
        else if (UnwrapNullable(conversion.Type) is INamedTypeSymbol { IsTupleType: true } target)
        {
            CheckTupleBoundary(context, conversion.Operand, target, symbols, runnable);
        }
    }

    private static void CheckCoalesce(
        OperationAnalysisContext context,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        if (ReadRunnableOperand(context.Operation, runnable) is { } operand)
        {
            CheckRunnableValue(context, operand, symbols, direct: false);
        }
    }

    private static IOperation? ReadRunnableOperand(IOperation operation, ImmutableArray<INamedTypeSymbol> runnable)
        => operation switch
        {
            IConversionOperation conversion when IsRunnable(conversion.Type, runnable) => conversion.Operand,
            // Roslyn stores the conversion of the left operand on the coalescing operation itself.
            ICoalesceOperation { ValueConversion: { Exists: true, IsIdentity: false, IsUserDefined: false } } coalesce
                when IsRunnable(coalesce.Type, runnable) => coalesce.Value,
            _ => null
        };

    private static void CheckRunnableValue(
        OperationAnalysisContext context,
        IOperation value,
        KnownTypeSymbols symbols,
        bool direct)
    {
        // When the whole expression becomes runnable, neither concrete operand has its own runnable conversion.
        switch (value)
        {
            case ICoalesceOperation { Type.TypeKind: TypeKind.Class or TypeKind.Struct } coalesce
                when !coalesce.ValueConversion.IsUserDefined:
                CheckRunnableValue(context, coalesce.Value, symbols, direct);
                CheckRunnableValue(context, coalesce.WhenNull, symbols, direct);
                break;
            case ICoalesceAssignmentOperation { Type.TypeKind: TypeKind.Class or TypeKind.Struct } assignment:
                CheckRunnableValue(context, assignment.Target, symbols, direct);
                CheckRunnableValue(context, assignment.Value, symbols, direct);
                break;
            case IThrowOperation or IConversionOperation { Operand: IThrowOperation }:
                break;
            default:
                Check(context, value.Type, value.Syntax, value, symbols, direct);
                break;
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
            value = ReadLocalInitializer(local, context.CancellationToken);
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
            && IsRunnable(ForEachTypes.CollectionElementType(context.Compilation, collection), runnable))
        {
            CheckElements(context, source, spread.Operand, symbols);
        }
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
            || !StepRequirement.HasContract(type, context.Compilation, symbols))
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
