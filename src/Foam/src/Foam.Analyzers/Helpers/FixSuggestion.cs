using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Describes a source edit independently of the syntax used to compose the work.
/// </summary>
internal abstract class FixSuggestion
{
    private FixSuggestion() { }

    public abstract string Render(CompositionStyle style);

    public sealed class CheckBefore(string source, string value, string check, string call, string result)
        : FixSuggestion
    {
        public override string Render(CompositionStyle style)
            => style switch
            {
                CompositionStyle.Query =>
                    $"from {value} in {source} where {check} from {result} in {call} select {result}",
                _ => $"{Operand(source)}.Do({value} => {check}).Then({value} => {call})"
            };
    }

    public sealed class KeepValue(string source, string value, string work, string result) : FixSuggestion
    {
        public override string Render(CompositionStyle style)
            => style switch
            {
                CompositionStyle.Query => $"from {value} in {source} from {result} in {work} select {result}",
                _ => $"{Operand(source)}.Then({value} => {work})"
            };
    }

    public sealed class RetypeHandler(string source, string errorType, string error, string handler) : FixSuggestion
    {
        // There is no query clause for recovery; keep the authored query as the receiver.
        public override string Render(CompositionStyle style)
            => $"{Operand(source)}.OrElse({error} => {error} switch {{ {errorType} => {handler}, _ => {error} }})";
    }

    public sealed class WrapInProvide(string source, string resource) : FixSuggestion
    {
        public override string Render(CompositionStyle style) => $"Flow.Provide({source}, {resource})";
    }

    public sealed class AddUsingStatic(string factoryType) : FixSuggestion
    {
        public override string Render(CompositionStyle style) => $"using static {factoryType};";
    }

    public sealed class KeepContinuation(string source, string continuation) : FixSuggestion
    {
        public override string Render(CompositionStyle style) => $"{Operand(source)}.Then({continuation})";
    }

    internal static string? ReadCode(ExpressionSyntax expression)
    {
        var trivia = expression
            .DescendantTrivia()
            .Where(static item => !item.IsKind(SyntaxKind.WhitespaceTrivia))
            .ToArray();
        if (trivia.Any(static item => item.IsDirective))
        {
            return null;
        }

        var cleaned = expression.ReplaceTrivia(trivia, static (_, _) => SyntaxFactory.Space);
        var code = trivia.Any(static item => item.IsKind(SyntaxKind.EndOfLineTrivia))
            ? cleaned.NormalizeWhitespace(indentation: "", eol: " ").ToString()
            : cleaned.ToString();
        // A multiline token (such as a raw string) cannot be flattened without changing its value.
        return code == FoamMessage.SingleLine(code) ? code : null;
    }

    private static string Operand(string code)
        => SyntaxFactory.ParseExpression(code) switch
        {
            InvocationExpressionSyntax
            or SimpleNameSyntax
            or MemberAccessExpressionSyntax
            or ParenthesizedExpressionSyntax
            or ObjectCreationExpressionSyntax => code,
            _ => $"({code})"
        };
}
