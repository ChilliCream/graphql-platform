using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

internal static class PrivateResultMethods
{
    public const string CopyOperation = "ResultMethod";
    public const string ErrorWitness = "ResultMethod";

    public static bool IsCandidate(IMethodSymbol method, INamedTypeSymbol? owner, KnownTypeSymbols symbols)
        => !method.IsAsync && method.RefKind == RefKind.None && method.Name != "Execute"
        && LeafOutcomes.IsPrivateResultMethod(method, owner, symbols);

    public static MethodDeclarationSyntax? FindBody(IMethodSymbol method, CancellationToken cancellationToken)
        => (method.PartialImplementationPart ?? method)
            .DeclaringSyntaxReferences.FirstOrDefault()
            ?.GetSyntax(cancellationToken)
            is MethodDeclarationSyntax declaration
        && (declaration.Body is not null || declaration.ExpressionBody is not null)
            ? declaration
            : null;
}
