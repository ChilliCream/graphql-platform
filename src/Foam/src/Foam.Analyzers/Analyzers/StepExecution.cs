using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Identifies authored execution methods and their contracts in the final compilation.
/// </summary>
internal static class StepExecution
{
    public static IMethodSymbol? FindMethod(SyntaxNodeAnalysisContext context, INamedTypeSymbol marker)
    {
        var syntax = (MethodDeclarationSyntax)context.Node;
        return
            syntax.Identifier.ValueText == "Execute"
            && syntax.Parent is RecordDeclarationSyntax
            && context.SemanticModel.GetDeclaredSymbol(syntax, context.CancellationToken) is { } method
            && method
                .ContainingType.GetAttributes()
                .Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, marker))
            ? method
            : null;
    }

    public static bool IsPrivateComposition(
        IMethodSymbol method,
        KnownTypeSymbols symbols,
        CancellationToken token,
        bool includeRejected = false)
        => method.DeclaredAccessibility == Accessibility.Private
        && method.Name != "Execute"
        && method.ReturnType.IsDefinition(symbols.Step)
        && PrivateCompositions.FindGeneratedType(method.ContainingType, method.Name, token, includeRejected)
            is not null;

    public static IMethodSymbol? FindPrivateComposition(
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols,
        bool includeRejected = false)
        => context.Node is MethodDeclarationSyntax { Parent: RecordDeclarationSyntax } syntax
        && context.SemanticModel.GetDeclaredSymbol(syntax, context.CancellationToken) is { } method
        && IsPrivateComposition(method, symbols, context.CancellationToken, includeRejected)
            ? method
            : null;

    public static bool IsComposition(SyntaxNodeAnalysisContext context, IMethodSymbol method, KnownTypeSymbols symbols)
        => method.ReturnType.IsDefinition(symbols.Step)
        && (!context.IsGeneratedCode || method.ContainingType.HasAttribute(symbols.StepContractAttribute));

    public static AttributeData? FindLeafContract(IMethodSymbol method, KnownTypeSymbols symbols)
    {
        if (!LeafOutcomes.ReturnsOutcome(method.ReturnType, symbols))
        {
            return null;
        }

        var contract = method
            .ContainingType.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass.IsDefinition(symbols.StepContractAttribute));
        return
            contract?.ConstructorArguments is { Length: 1 or 5 } arguments
            && arguments[0] is { Kind: TypedConstantKind.Array, IsNull: false }
            ? contract
            : null;
    }
}
