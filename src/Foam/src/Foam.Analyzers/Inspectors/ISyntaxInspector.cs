using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Inspectors;

internal interface ISyntaxInspector
{
    bool TryHandle(
        KnownTypeSymbols symbols,
        SyntaxNode node,
        SemanticModel model,
        CancellationToken cancellationToken,
        out SyntaxInfo? info);
}
