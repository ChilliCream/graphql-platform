using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

internal static class DiagnosticSource
{
    private static readonly char[] s_layout = ['\r', '\n', '\u0085', '\u2028', '\u2029', '/'];

    public static string Quote(string expression)
        => expression.IndexOfAny(s_layout) < 0 ? expression : Quote(SyntaxFactory.ParseExpression(expression));

    public static string Quote(SyntaxNode node)
    {
        var text = node.SyntaxTree.TryGetText(out var source) ? source.ToString(node.Span) : node.ToString();
        if (text.IndexOfAny(s_layout) < 0)
        {
            return text;
        }

        if (node is { ContainsDirectives: true } or { ContainsDiagnostics: true })
        {
            return FoamMessage.SingleLine(text);
        }

        var quoted = new StringBuilder(text.Length);
        var offset = node.SpanStart;
        var end = 0;
        var previous = SyntaxKind.None;
        foreach (var token in node.DescendantTokens())
        {
            var start = token.SpanStart - offset;
            var gap = start - end;
            if (gap > 0)
            {
                // Between tokens, a slash starts a comment. Otherwise keep same-line whitespace as written.
                if (text.IndexOfAny(s_layout, end, gap) < 0)
                {
                    quoted.Append(text, end, gap);
                }
                else if (NeedsSpace(previous, token))
                {
                    quoted.Append(' ');
                }
            }

            var length = token.Span.Length;
            quoted.Append(text, start, length);
            end = start + length;
            previous = token.Kind();
        }

        // Only literal text can still span lines here, including text split across interpolation tokens.
        return FoamMessage.SingleLine(quoted.ToString());
    }

    private static bool NeedsSpace(SyntaxKind previous, SyntaxToken next)
        => previous is not (SyntaxKind.OpenParenToken or SyntaxKind.OpenBracketToken)
        && next.Kind()
            is not (
                SyntaxKind.CloseParenToken
                or SyntaxKind.CloseBracketToken
                or SyntaxKind.DotToken
                or SyntaxKind.CommaToken
                or SyntaxKind.SemicolonToken)
        && !(next.IsKind(SyntaxKind.QuestionToken) && next.Parent is ConditionalAccessExpressionSyntax);
}
