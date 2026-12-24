using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Helpers;

internal static class ProjectionNames
{
    public static Dictionary<string, List<Declaration>>? ReadDeclarations(SyntaxNode projection)
    {
        Dictionary<string, List<Declaration>>? declarations = null;
        foreach (var node in projection.DescendantNodesAndSelf())
        {
            switch (node)
            {
                case VariableDeclaratorSyntax local when local.Parent?.Parent is { } owner:
                    Add(local.Identifier, owner is LocalDeclarationStatementSyntax ? owner.Parent ?? owner : owner);
                    break;
                case SingleVariableDesignationSyntax variable:
                    Add(variable.Identifier, DesignationScope(variable, projection));
                    break;
                case ForEachStatementSyntax loop:
                    Add(loop.Identifier, loop.Statement);
                    break;
                case CatchDeclarationSyntax error when error.Parent is CatchClauseSyntax clause:
                    Add(error.Identifier, clause);
                    break;
                case ParameterSyntax parameter when parameter.Parent is { } parent:
                    Add(parameter.Identifier, parent is ParameterListSyntax ? parent.Parent ?? parent : parent);
                    break;
                case TypeParameterSyntax parameter
                    when parameter.Parent?.Parent is LocalFunctionStatementSyntax function:
                    Add(parameter.Identifier, function);
                    break;
                case LocalFunctionStatementSyntax local:
                    Add(local.Identifier, local.Parent ?? projection);
                    break;
                case FromClauseSyntax from:
                    AddRange(from.Identifier, from);
                    break;
                case LetClauseSyntax let:
                    AddRange(let.Identifier, let);
                    break;
                case JoinClauseSyntax { Into: null, Parent: QueryBodySyntax body } join:
                    // The right key ends the clause, so one scope covers the key and the clauses after it.
                    AddSpan(
                        join.Identifier,
                        TextSpan.FromBounds(join.RightExpression.SpanStart, body.SelectOrGroup.Span.End));
                    break;
                case JoinClauseSyntax join:
                    Add(join.Identifier, join.RightExpression);
                    break;
                case JoinIntoClauseSyntax into when into.Parent is JoinClauseSyntax join:
                    AddRange(into.Identifier, join);
                    break;
                case QueryContinuationSyntax continuation:
                    Add(continuation.Identifier, continuation.Body);
                    break;
            }

            void Add(SyntaxToken token, SyntaxNode scope) => AddSpan(token, scope.Span);

            void AddRange(SyntaxToken token, QueryClauseSyntax clause)
            {
                var body = clause.Parent is QueryExpressionSyntax query ? query.Body : clause.Parent as QueryBodySyntax;
                if (body is not null)
                {
                    AddSpan(token, TextSpan.FromBounds(clause.Span.End, body.SelectOrGroup.Span.End));
                }
            }

            void AddSpan(SyntaxToken token, TextSpan span)
            {
                if (token.ValueText.Length == 0)
                {
                    return;
                }
                declarations ??= new(StringComparer.Ordinal);
                if (!declarations.TryGetValue(token.ValueText, out var matches))
                {
                    declarations[token.ValueText] = matches = [];
                }
                var conflictsWithParameter = true;
                var isInQueryLambda = false;
                for (var ancestor = node; ancestor != projection; ancestor = ancestor.Parent!)
                {
                    if (ancestor is AnonymousFunctionExpressionSyntax
                        || ancestor is LocalFunctionStatementSyntax && ancestor != node)
                    {
                        conflictsWithParameter = false;
                        break;
                    }
                    isInQueryLambda |= IsQueryLambda(ancestor);
                }
                matches.Add(new(span, token.Span, conflictsWithParameter, isInQueryLambda));
            }
        }
        return declarations;
    }

    // C# compiles these parts of a query as lambdas, so a name can be declared there again.
    private static bool IsQueryLambda(SyntaxNode node)
        => node.Parent switch
        {
            FromClauseSyntax from => from.Parent is QueryBodySyntax,
            JoinClauseSyntax join => node == join.LeftExpression || node == join.RightExpression,
            QueryClauseSyntax or SelectOrGroupClauseSyntax => true,
            _ => false
        };

    private static SyntaxNode DesignationScope(SingleVariableDesignationSyntax variable, SyntaxNode projection)
    {
        for (SyntaxNode? node = variable; node is not null && node != projection; node = node.Parent)
        {
            switch (node)
            {
                case ForEachVariableStatementSyntax loop when loop.Variable.Span.Contains(variable.Span):
                    return loop.Statement;
                case WhileStatementSyntax
                or DoStatementSyntax
                or ForStatementSyntax
                or UsingStatementSyntax
                or FixedStatementSyntax
                or BlockSyntax
                or SwitchSectionSyntax
                or SwitchExpressionArmSyntax
                or CatchClauseSyntax
                or QueryClauseSyntax
                or SelectOrGroupClauseSyntax:
                    return node;
                case AnonymousFunctionExpressionSyntax lambda:
                    return lambda.Body;
                case LocalFunctionStatementSyntax { ExpressionBody.Expression: { } expression }:
                    return expression;
            }
        }
        return projection;
    }

    public static bool IsReadName(IdentifierNameSyntax identifier)
        => identifier.Parent is not MemberAccessExpressionSyntax member || member.Name != identifier;

    // The uses of names that a projection takes from outside itself, in document order.
    public static IEnumerable<IdentifierNameSyntax> ReadOuterUses(
        SyntaxNode projection,
        Dictionary<string, List<Declaration>>? declarations)
        => projection
            .DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Where(identifier =>
                IsUnqualifiedName(identifier)
                && !(
                    declarations?.TryGetValue(identifier.Identifier.ValueText, out var locals) == true
                    && locals.Any(local => local.Scope.Contains(identifier.Span)))
            );

    public static bool IsUnqualifiedName(IdentifierNameSyntax identifier)
        => identifier.Parent switch
        {
            MemberAccessExpressionSyntax member => member.Name != identifier,
            MemberBindingExpressionSyntax => false,
            QualifiedNameSyntax qualified => qualified.Right != identifier,
            AliasQualifiedNameSyntax or NameColonSyntax or NameEqualsSyntax => false,
            _ => true
        };

    public readonly record struct Declaration(
        TextSpan Scope,
        TextSpan Name,
        bool ConflictsWithParameter,
        bool IsInQueryLambda);
}
