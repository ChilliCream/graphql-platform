using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

internal static class OperationBinding
{
    private static readonly ConditionalWeakTable<SemanticModel, ConcurrentDictionary<int, bool>> s_members = new();

    public static IOperation? Read(SemanticModel model, SyntaxNode node, CancellationToken cancellationToken)
        => CanReadMember(model, node, cancellationToken) ? model.GetOperation(node, cancellationToken) : null;

    // Roslyn builds the operation for the entire member, even when queried for a single expression.
    public static bool CanReadMember(SemanticModel model, SyntaxNode node, CancellationToken cancellationToken)
    {
        var member = node.FirstAncestorOrSelf<MemberDeclarationSyntax>();
        var scope = member is null or GlobalStatementSyntax ? node.AncestorsAndSelf().Last() : member;
        var members = s_members.GetOrCreateValue(model);
        if (!members.TryGetValue(scope.SpanStart, out var canRead))
        {
            canRead = FindUntypedSource(model, scope, cancellationToken) is null;
            members.TryAdd(scope.SpanStart, canRead);
        }
        return canRead;
    }

    public static FromClauseSyntax? FindUntypedSource(
        SemanticModel model,
        SyntaxNode scope,
        CancellationToken cancellationToken)
    {
        var nodes = scope is CompilationUnitSyntax unit
            ? unit.Members.OfType<GlobalStatementSyntax>().SelectMany(static statement => statement.DescendantNodes())
            : scope.DescendantNodesAndSelf();
        // A source can be unbound because the type of the source depends on generated code.
        return nodes
            .OfType<FromClauseSyntax>()
            .FirstOrDefault(from =>
                from.Type is not null && model.GetTypeInfo(from.Expression, cancellationToken).Type is null
            );
    }
}
