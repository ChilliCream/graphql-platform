using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Follows the value of a composition back to the operation that produces it. <c>Then</c> and <c>Map</c> replace the
/// value before them, a query has the value of its <c>select</c>, and a name can read one part of a group.
/// </summary>
internal static partial class UnboundValues
{
    /// <summary>
    /// Marks an expression that stands for a step whose value has no certain type.
    /// </summary>
    public static SyntaxAnnotation UncertainStep { get; } = new(nameof(UncertainStep));

    /// <summary>
    /// Reports whether C# can give the value of a composition another type once the steps are generated. A guess in a
    /// value that the composition discards or replaces does not count.
    /// </summary>
    public static bool IsUncertainResult(
        SemanticModel model,
        ExpressionSyntax composition,
        CancellationToken cancellationToken)
        => DecideType(
            model,
            [composition],
            cancellationToken,
            isStepKnown: true,
            countsSteps: true,
            followsResult: true);

    // Reports whether the value of the operation or the query around the node can take its type from the node.
    private static bool ReachesResult(
        SemanticModel model,
        SyntaxNode node,
        SyntaxNode source,
        CancellationToken cancellationToken)
    {
        if (node == source)
        {
            return true;
        }

        if (node
            is QueryClauseSyntax
                or SelectOrGroupClauseSyntax { Parent: QueryBodySyntax { Continuation: not null } })
        {
            var query = node.FirstAncestorOrSelf<QueryExpressionSyntax>()!;
            return !model
                .GetTypeInfo(query, cancellationToken)
                .Type.IsDefinition(KnownTypeSymbols.GetOrCreate(model.Compilation).Step);
        }

        if (node is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } argument)
        {
            return FindOperation(model, call, cancellationToken) is not { } operation
                || !KeepsReceiver(operation)
                || DecidesType([operation.ConstructedFrom], argument, static method => method.ReturnType);
        }

        return node.Parent is not MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax next } member
            || member == source
            || member.Expression != node
            || FindOperation(model, next, cancellationToken) is not { } following
            || KeepsReceiver(following);
    }

    // The part of a group that the name reads, as in 'WhenAll(first, second).Map((a, b) => a)' or 'group.Item1'.
    private static ExpressionSyntax? FindGroupPart(
        SemanticModel model,
        ISymbol variable,
        IdentifierNameSyntax name,
        CancellationToken cancellationToken)
    {
        var declaration = variable.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken);
        if (declaration is null || declaration.SyntaxTree != model.SyntaxTree)
        {
            return null;
        }

        if (declaration is FromClauseSyntax from)
        {
            return FindPart(model, from.Expression, FindItem(model, name, cancellationToken), cancellationToken);
        }
        if (declaration is not ParameterSyntax { Type: null } parameter
            || parameter.FirstAncestorOrSelf<LambdaExpressionSyntax>() is not { } lambda
            || lambda.Ancestors().First(static node => node is not ParenthesizedExpressionSyntax)
                is not ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
            || FindOperation(model, call, cancellationToken) is null)
        {
            return null;
        }

        var parameters = ReadParameters(lambda);
        var index = parameters.Count == 1 ? FindItem(model, name, cancellationToken) : parameters.IndexOf(parameter);
        return FindPart(model, ((MemberAccessExpressionSyntax)call.Expression).Expression, index, cancellationToken);
    }

    // The index of the tuple element that the code reads from the variable, or -1 when it reads the whole value.
    private static int FindItem(SemanticModel model, IdentifierNameSyntax variable, CancellationToken cancellationToken)
        => variable.Parent is MemberAccessExpressionSyntax member
        && member.Expression == variable
        && model.GetSymbolInfo(member, cancellationToken).Symbol
            is IFieldSymbol { ContainingType: { IsTupleType: true } tuple } field
            ? tuple.TupleElements.IndexOf(field, SymbolEqualityComparer.Default)
            : -1;

    private static ExpressionSyntax? FindPart(
        SemanticModel model,
        ExpressionSyntax group,
        int index,
        CancellationToken cancellationToken)
    {
        if (index < 0
            || SymbolExtensions.Unwrap(group) is not InvocationExpressionSyntax call
            || model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol method)
        {
            return null;
        }

        var arguments = call.ArgumentList.Arguments;
        var definition = method.ConstructedFrom;
        if (FindOperation(model, call, cancellationToken) is { ReducedFrom: { } operation })
        {
            // 'Do' has the group that it receives.
            return
                SymbolEqualityComparer.Default.Equals(operation.ReturnType, operation.Parameters[0].Type)
                && !arguments.Any(argument => DecidesType([definition], argument, static item => item.ReturnType))
                ? FindPart(model, ((MemberAccessExpressionSyntax)call.Expression).Expression, index, cancellationToken)
                : null;
        }

        // 'WhenAll' and 'Validate' have a type parameter for the value of each step.
        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        if (!method.ContainingType.IsDefinition(symbols.Flow)
            || definition.ReturnType is not INamedTypeSymbol { Arity: 1 } step
            || step.TypeArguments[0] is not INamedTypeSymbol { IsTupleType: true } parts
            || index >= parts.TupleElements.Length)
        {
            return null;
        }

        var part = parts.TupleElements[index].Type;
        return arguments
            .FirstOrDefault(argument =>
                FindParameter(definition, argument)?.Type is INamedTypeSymbol { Arity: 1 } input
                && input.IsDefinition(symbols.Step)
                && SymbolEqualityComparer.Default.Equals(input.TypeArguments[0], part)
            )
            ?.Expression;
    }

    // The operation of Foam that follows a step, such as 'Then' or 'Do'.
    private static IMethodSymbol? FindOperation(
        SemanticModel model,
        InvocationExpressionSyntax call,
        CancellationToken cancellationToken)
    {
        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        return
            model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol { ReducedFrom: not null } method
            && (method.ContainingType.IsDefinition(symbols.StepExtensions)
                || method.ContainingType.IsDefinition(symbols.Flow))
            ? method
            : null;
    }

    private static bool KeepsReceiver(IMethodSymbol operation)
        => SharesTypeParameter(operation.ReducedFrom!.Parameters[0].Type, operation.ReducedFrom.ReturnType);
}
