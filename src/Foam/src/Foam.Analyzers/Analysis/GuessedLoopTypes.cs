using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the types that C# takes from a loop it bound to the wrong overload. The value of an earlier step has no type
/// before its factory is generated. A body such as <c>Ok(item)</c> then returns a step that also converts to
/// <c>IStep&lt;Unit&gt;</c>, and C# selects the <c>ForEach</c> that collects nothing.
/// </summary>
internal static class GuessedLoopTypes
{
    /// <summary>
    /// Reports whether <c>Unit</c> in the type of the expression can come from such a loop.
    /// </summary>
    public static bool Contains(
        SemanticModel model,
        KnownTypeSymbols symbols,
        ExpressionSyntax expression,
        ITypeSymbol type,
        CancellationToken cancellationToken)
        => HasUnit(symbols, type) && ReadsLoop(model, symbols, expression, [], cancellationToken);

    private static bool HasUnit(KnownTypeSymbols symbols, ITypeSymbol type)
        => SymbolExtensions.HasTypePart(type, part => part.IsDefinition(symbols.Unit));

    // A chain can read a variable many times. Its sources are followed once.
    private static bool ReadsLoop(
        SemanticModel model,
        KnownTypeSymbols symbols,
        SyntaxNode node,
        HashSet<SyntaxNode> followed,
        CancellationToken cancellationToken)
        => node switch
        {
            InvocationExpressionSyntax call when IsGuessed(model, symbols, call, cancellationToken) => true,
            // The value of the receiver reaches the result only through the parameter of the lambda.
            InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Then" or "Map" }
            } call when call.ArgumentList.Arguments.All(static item => item.Expression is LambdaExpressionSyntax) =>
                ReadsLoop(model, symbols, call.ArgumentList, followed, cancellationToken),
            FromClauseSyntax => false,
            IdentifierNameSyntax name => FindSources(model, symbols, name, followed, cancellationToken)
                .Any(source => ReadsLoop(model, symbols, source, followed, cancellationToken)),
            _ => node.ChildNodes().Any(child => ReadsLoop(model, symbols, child, followed, cancellationToken))
        };

    // The expressions that supply the value of a lambda parameter, a range variable or a pattern variable.
    private static IEnumerable<SyntaxNode> FindSources(
        SemanticModel model,
        KnownTypeSymbols symbols,
        IdentifierNameSyntax name,
        HashSet<SyntaxNode> followed,
        CancellationToken cancellationToken)
    {
        if (model.GetTypeInfo(name, cancellationToken).Type is not { } type
            || !HasUnit(symbols, type)
            || model.GetSymbolInfo(name, cancellationToken).Symbol?.DeclaringSyntaxReferences.FirstOrDefault()
                is not { } reference)
        {
            return [];
        }

        var declaration = reference.GetSyntax(cancellationToken);
        if (!followed.Add(declaration))
        {
            return [];
        }

        return declaration switch
        {
            FromClauseSyntax from => [from.Expression],
            LetClauseSyntax let => [let.Expression],
            SingleVariableDesignationSyntax variable => variable.FirstAncestorOrSelf<ExpressionSyntax>() switch
            {
                IsPatternExpressionSyntax match => [match.Expression],
                SwitchExpressionSyntax match => [match.GoverningExpression],
                _ => []
            },
            // Another lambda of the same call receives a value. It does not supply one.
            ParameterSyntax parameter
                when parameter.FirstAncestorOrSelf<LambdaExpressionSyntax>()
                    is { Parent: ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } } => call
                .ArgumentList.Arguments.Where(static argument => argument.Expression is not LambdaExpressionSyntax)
                .Prepend<SyntaxNode>((call.Expression as MemberAccessExpressionSyntax)?.Expression ?? call.Expression),
            _ => []
        };
    }

    /// <summary>
    /// Reports whether the call is a loop that C# bound to the wrong overload.
    /// </summary>
    public static bool IsGuessed(
        SemanticModel model,
        KnownTypeSymbols symbols,
        InvocationExpressionSyntax call,
        CancellationToken cancellationToken)
        => SymbolExtensions.NameOf(call.Expression) is "ForEach" or "ParallelForEach"
        && call.ArgumentList.Arguments.Count >= 2
        && model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol { Arity: 1 } method
        && method.ContainingType.IsDefinition(symbols.Flow)
        && SymbolExtensions.Unwrap(SymbolExtensions.ArgumentFor(call.ArgumentList.Arguments, 1, "body"))
            is LambdaExpressionSyntax { Body: ExpressionSyntax body }
        && model.GetTypeInfo(body, cancellationToken).Type is { } result
        && ValueExpressionInspector.HasUnboundPart(result);
}
