using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads the type that C# gives a pattern variable. With nullable analysis, the symbol of the variable has the type of
/// the value that reaches it. That is dynamic for <c>value is object x</c> with a dynamic value, where C# declares an
/// object. The pattern has the type of C#.
/// </summary>
internal static class PatternVariableTypes
{
    public static ITypeSymbol Read(
        SemanticModel model,
        SingleVariableDesignationSyntax variable,
        ITypeSymbol declared,
        CancellationToken cancellationToken)
    {
        var type = variable.Parent switch
        {
            PatternSyntax pattern => model.GetTypeInfo(pattern, cancellationToken).ConvertedType,
            // The parts of `var (a, b)` have no pattern of their own, but an operation that knows the type.
            _ when SymbolExtensions.ContainsDynamic(declared) => (
                OperationBinding.Read(model, variable, cancellationToken) as IDeclarationPatternOperation)?.InputType,
            _ => null
        };
        return
            type is not null
            && (SymbolExtensions.ContainsDynamic(type) || SymbolExtensions.ContainsDynamic(declared))
            && !SymbolEqualityComparer.Default.Equals(type, declared)
            ? type
            : declared;
    }

    /// <summary>
    /// Whether the inferred type of the expression can have dynamic where C# has object, because the expression reads a
    /// pattern variable.
    /// </summary>
    public static bool CanMistakeDynamic(
        SemanticModel model,
        ExpressionSyntax expression,
        CancellationToken cancellationToken)
        => SymbolExtensions.Unwrap(expression)
            // These write their type.
            is not (ObjectCreationExpressionSyntax or ArrayCreationExpressionSyntax or CastExpressionSyntax)
        && expression
            .DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(name =>
                model.GetTypeInfo(name, cancellationToken).Type is { } read
                && SymbolExtensions.ContainsDynamic(read)
                && model.GetSymbolInfo(name, cancellationToken).Symbol is ILocalSymbol local
                && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                    is SingleVariableDesignationSyntax variable
                && model.GetDeclaredSymbol(variable, cancellationToken) is ILocalSymbol { Type: var declared }
                && !SymbolExtensions.ContainsDynamic(Read(model, variable, declared, cancellationToken))
            );
}
