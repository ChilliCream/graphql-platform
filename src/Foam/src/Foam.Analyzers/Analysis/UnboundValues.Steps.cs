using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the calls that C# can bind to another member once the steps of the project are generated. A step then has the
/// interface <c>IStep&lt;T&gt;</c> and a factory.
/// </summary>
internal static partial class UnboundValues
{
    private static bool DependsOnStep(
        SemanticModel model,
        ExpressionSyntax expression,
        SyntaxNode source,
        CancellationToken cancellationToken)
        => expression is SimpleNameSyntax name && CompetesWithFactory(model, name, cancellationToken)
        || expression is GenericNameSyntax generic && TakesStepAsTypeArgument(model, generic, cancellationToken)
        || SelectsMember(model, expression, source, cancellationToken)
            && CanBecomeStep(model, expression, cancellationToken);

    // An extension on another group can supply the recovery type of an invalid call without binding to it.
    public static bool IsRecoveredGroupedCall(
        SemanticModel model,
        SimpleNameSyntax name,
        CancellationToken cancellationToken)
    {
        if (name.Parent is not MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } member
            || member.Name != name
            || call.Expression != member
            || model.GetSymbolInfo(call, cancellationToken).Symbol is not null
            || model.GetTypeInfo(call, cancellationToken).Type
                is not INamedTypeSymbol { ContainingType: { } group } type)
        {
            return false;
        }

        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        return type.HasAttribute(symbols.StepContractAttribute)
            && FactoryNameResolver.FindQualifiedSourceScope(model, member, symbols, cancellationToken)
                is INamedTypeSymbol source
            && !SymbolEqualityComparer.Default.Equals(group, source);
    }

    // A step meets a constraint such as 'where T : IStep<Box>' only when it has its interface.
    private static bool TakesStepAsTypeArgument(
        SemanticModel model,
        GenericNameSyntax name,
        CancellationToken cancellationToken)
        => model.GetSymbolInfo(name, cancellationToken).Symbol is not INamespaceOrTypeSymbol
        && name.TypeArgumentList.Arguments.Any(argument =>
            model.GetTypeInfo(argument, cancellationToken).Type is { } type && ContainsStep(model, type)
        );

    // A static import puts a helper method next to the factory of a step with the same name. A method of the
    // composition hides that factory.
    private static bool CompetesWithFactory(
        SemanticModel model,
        SimpleNameSyntax name,
        CancellationToken cancellationToken)
    {
        if (name.Parent is MemberAccessExpressionSyntax member && member.Name == name
            || model.GetSymbolInfo(name, cancellationToken).Symbol
                is not IMethodSymbol { MethodKind: MethodKind.Ordinary } method
            || !ImportedStepContracts.For(model.Compilation).HasSourceStep(method.Name))
        {
            return false;
        }

        for (
            var type = model.GetEnclosingSymbol(name.SpanStart, cancellationToken)?.ContainingType;
            type is not null;
            type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, method.ContainingType))
            {
                return false;
            }
        }
        return true;
    }

    // An argument, an operand and the receiver of an extension member select the member that C# binds. A type finds its
    // own members whatever interfaces it has.
    private static bool SelectsMember(
        SemanticModel model,
        ExpressionSyntax expression,
        SyntaxNode source,
        CancellationToken cancellationToken)
    {
        SyntaxNode value = expression;
        while (value != source && PassesOn(value.Parent!))
        {
            value = value.Parent!;
        }

        return value != source
            && value.Parent switch
            {
                NameColonSyntax or NameEqualsSyntax or InvocationExpressionSyntax => false,
                ElementAccessExpressionSyntax element => element.Expression != value
                    || OperationBinding.Read(model, element, cancellationToken)
                        is IPropertyReferenceOperation { Property.ContainingType.IsExtension: true }
                            or IImplicitIndexerReferenceOperation { IndexerSymbol.ContainingType.IsExtension: true },
                MemberAccessExpressionSyntax member => member.Expression == value
                    && model.GetSymbolInfo(member, cancellationToken).Symbol
                        is null or IMethodSymbol { ReducedFrom: not null } or { ContainingType.IsExtension: true },
                _ => true
            };

        static bool PassesOn(SyntaxNode parent)
            => parent
                is ParenthesizedExpressionSyntax
                    or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression }
                    or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression }
                    or ConditionalExpressionSyntax
                    or SwitchExpressionSyntax
                    or SwitchExpressionArmSyntax
                    or TupleExpressionSyntax
                    or ArgumentSyntax { Parent: TupleExpressionSyntax };
    }

    // A pattern can take a value apart with an extension member, and C# selects another one once a step has its
    // interface. C# also gives a variable the common type of the types that 'or' combines, which can be that interface.
    private static bool ReadsExtensionOfStep(
        SemanticModel model,
        SyntaxNode? declaration,
        CancellationToken cancellationToken)
    {
        if (declaration is not SingleVariableDesignationSyntax variable
            || ForEachSourceBinding.FindMatch(variable) is not { } match)
        {
            return false;
        }

        // C# has no operation for the syntax of 'var (x, y)', only for the test around it.
        var pattern = OperationBinding.Read(model, match.Pattern.Parent!, cancellationToken) switch
        {
            IIsPatternOperation test => test.Pattern,
            ISwitchExpressionArmOperation arm => arm.Pattern,
            _ => null
        };
        return pattern?
            .DescendantsAndSelf()
            .OfType<IPatternOperation>()
            .Any(part =>
                ReadMembers(part).Any(IsExtension) && ContainsStep(model, part.NarrowedType)
                || part is IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.Or } either
                    && (ContainsStep(model, either.LeftPattern.NarrowedType)
                        || ContainsStep(model, either.RightPattern.NarrowedType))
            ) == true;

        static IEnumerable<ISymbol?> ReadMembers(IPatternOperation pattern)
            => pattern switch
            {
                IRecursivePatternOperation value =>
                [
                    value.DeconstructSymbol,
                    .. value.PropertySubpatterns.Select(static part => (part.Member as IMemberReferenceOperation)?.Member)
                ],
                IListPatternOperation list => [list.LengthSymbol, list.IndexerSymbol],
                ISlicePatternOperation slice => [slice.SliceSymbol],
                _ => []
            };

        static bool IsExtension(ISymbol? member)
            => member is IMethodSymbol { IsExtensionMethod: true } or { ContainingType.IsExtension: true };
    }

    private static bool CanBecomeStep(
        SemanticModel model,
        ExpressionSyntax expression,
        CancellationToken cancellationToken)
    {
        var info = model.GetSymbolInfo(expression, cancellationToken);
        if (info.Symbol is INamespaceOrTypeSymbol name)
        {
            // The type is the receiver of a static extension member.
            return name is ITypeSymbol receiver
                && expression.Parent is MemberAccessExpressionSyntax
                && ContainsStep(model, receiver);
        }

        var type = model.GetTypeInfo(expression, cancellationToken).Type;
        if (type is not null)
        {
            return ValueExpressionInspector.IsUnbound(type) || ContainsStep(model, type);
        }

        // A name without a type is a method group, or a factory that does not exist yet. A method that takes any step
        // fits a delegate that passes a step of the project once that step has its interface.
        var methods = info.Symbol is { } bound ? [bound] : info.CandidateSymbols;
        var step = KnownTypeSymbols.GetOrCreate(model.Compilation).Step;
        return expression is SimpleNameSyntax or MemberAccessExpressionSyntax
            && (methods.IsEmpty
                || methods.OfType<IMethodSymbol>().Any(method =>
                    ContainsStep(model, method.ReturnType)
                    || method.Parameters.Any(parameter =>
                        SymbolExtensions.HasTypePart(parameter.Type, part => part.IsDefinition(step))
                    )
                ));
    }

    private static bool ContainsStep(SemanticModel model, ITypeSymbol value)
    {
        for (var part = value; part is not null; part = part.BaseType)
        {
            if (SymbolExtensions.HasTypePart(part, IsSourceStep))
            {
                return true;
            }
        }
        return value.AllInterfaces.Any(item => SymbolExtensions.HasTypePart(item, IsSourceStep));

        bool IsSourceStep(ITypeSymbol part)
            => SymbolEqualityComparer.Default.Equals(part.ContainingAssembly, model.Compilation.Assembly)
            && part.HasAttribute(KnownTypeSymbols.GetOrCreate(model.Compilation).StepAttribute);
    }
}
