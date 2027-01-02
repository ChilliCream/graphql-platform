using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the closest composition syntax at an authored diagnostic location.
/// </summary>
internal static class CompositionStyleDetector
{
    public static CompositionStyle At(Location location)
    {
        if (location.SourceTree is not { } tree)
        {
            return CompositionStyle.Fluent;
        }

        CompositionStyle? style = null;
        var site = tree.GetRoot().FindNode(location.SourceSpan, getInnermostNodeForTie: true);
        foreach (var node in site.AncestorsAndSelf())
        {
            switch (node)
            {
                case MethodDeclarationSyntax method:
                    return
                        method.Identifier.ValueText == "Execute"
                        && method.ParameterList.Parameters.Count == 0
                        && InnermostType(method.ReturnType) is GenericNameSyntax { Identifier.ValueText: "IStep" }
                        ? style ?? CompositionStyle.Fluent
                        : CompositionStyle.Fluent;
                case LocalFunctionStatementSyntax:
                    return CompositionStyle.Fluent;
                case QueryExpressionSyntax:
                    style ??= CompositionStyle.Query;
                    break;
                case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                    when !TakesComposedArgument(CallName(call)):
                case SelectClauseSyntax:
                    // Data expressions do not determine the style of their containing plan.
                    style = null;
                    break;
                case InvocationExpressionSyntax invocation when IsFluentCombinator(CallName(invocation)):
                    style ??= CompositionStyle.Fluent;
                    break;
            }
        }
        return CompositionStyle.Fluent;
    }

    private static TypeSyntax InnermostType(TypeSyntax type)
        => type switch
        {
            QualifiedNameSyntax qualified => qualified.Right,
            AliasQualifiedNameSyntax alias => alias.Name,
            _ => type
        };

    private static string? CallName(InvocationExpressionSyntax invocation)
        => invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            SimpleNameSyntax name => name.Identifier.ValueText,
            _ => null
        };

    private static bool IsFluentCombinator(string? name)
        => CompositionOperationTable.Has(name, CompositionOperationFlags.Combinator);

    private static bool TakesComposedArgument(string? name)
        => name == "Ok" || CompositionOperationTable.Has(name, CompositionOperationFlags.ComposedArgument);
}
