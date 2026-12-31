using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class HelperMappingTests
{
    [Theory]
    [InlineData("S.Wrap(S.Val<string>(\"v\" + x), MaybeNull(x))")]
    [InlineData("S.Wrap(MaybeNull(x).Length, S.Val<string>(\"v\" + x), MaybeNull(x), MaybeNull(x).Length)")]
    [InlineData("S.Wrap(0, S.Val<string>(\"v\" + x), MaybeNull(x), MaybeNull(x).Length)")]
    public void Generate_Should_MapTheWholeCallAndCopiedArguments_When_ACallHelperReplacesArguments(string call)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            public static partial class S
            {
                [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Wrap<T>(IStep<T> Child, T Extra) { private IStep<T> Execute() => Child; }
                [Step] public partial record WithPrefix<T>(int First, IStep<T> Child, T Extra, int Last)
                {
                    private IStep<T> Execute() => Child;
                }
            }
            [Step] public partial record Report
            {
                private static string? MaybeNull(int n) => n > 0 ? null : "ok";
                private IStep<int> Execute() => S.Val(3)
                    .Then(x => {{(
                call.Contains(", MaybeNull(x).Length)", StringComparison.Ordinal)
                    ? call.Replace("S.Wrap(", "S.WithPrefix(")
                    : call)}})
                    .Map(s => s?.Length ?? 0);
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = test.Compilation.SyntaxTrees.Single().GetRoot(cancellationToken);
        var original = root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single(static invocation => invocation.Expression.ToString() is "S.Wrap" or "S.WithPrefix");

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(cancellationToken);

        // assert
        Assert.DoesNotContain(diagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(diagnostics, static d => d.Id == "CS8619");
        var generated = Assert.Single(run.Result.GeneratedSources.SelectMany(source => source.SyntaxTree.GetRoot(cancellationToken)
            .DescendantNodes().OfType<InvocationExpressionSyntax>()), static invocation =>
            invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Wrap" or "WithPrefix" });
        var expected = original.GetLocation().GetLineSpan();
        var mapped = generated.GetLocation().GetMappedLineSpan();
        Assert.Equal(expected.Path, mapped.Path);
        Assert.Equal(expected.Span, mapped.Span);
        AssertCopiedTokens(original, generated);
        var dereferences = diagnostics.Where(static d => d.Id == "CS8602").ToArray();
        var authored = dereferences.Where(d => run.Input.ContainsSyntaxTree(d.Location.SourceTree))
            .Select(static d => d.Location.GetMappedLineSpan()).OrderBy(static location => location.StartLinePosition).ToArray();
        var copied = dereferences.Where(d => !run.Input.ContainsSyntaxTree(d.Location.SourceTree))
            .Select(static d => d.Location.GetMappedLineSpan()).OrderBy(static location => location.StartLinePosition).ToArray();
        Assert.Equal(authored.Select(static location => (location.Path, location.Span)),
            copied.Select(static location => (location.Path, location.Span)));
    }

    [Fact]
    public void Generate_Should_MapTheWholeCall_When_AFluentWrapperReplacesItsShortReceiver()
    {
        // arrange
        var test = new CompilationTest("""
            using System;
            using Foam;
            using Foam.Resilience;
            using static Foam.Flow;
            [Step] public partial record Report
            {
                private IStep<int> Execute() => Ok(1).Timeout(TimeSpan.FromSeconds(1));
            }
            """, withResilience: true);
        var cancellationToken = TestContext.Current.CancellationToken;
        var original = test.Compilation.SyntaxTrees.Single().GetRoot(cancellationToken)
            .DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(static call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Timeout" });

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var helper = Assert.Single(run.Result.GeneratedSources.SelectMany(source => source.SyntaxTree.GetRoot(cancellationToken)
            .DescendantNodes().OfType<MethodDeclarationSyntax>()), static method => method.Identifier.ValueText == "Execute_Call_Timeout");
        var generated = Assert.IsType<InvocationExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(helper.Body!.Statements.Single()).Expression);
        var authoredReceiver = ((MemberAccessExpressionSyntax)original.Expression).Expression;
        var generatedReceiver = ((MemberAccessExpressionSyntax)generated.Expression).Expression;
        Assert.Equal(original.GetLocation().GetLineSpan().Span, generated.GetLocation().GetMappedLineSpan().Span);
        // Both the synthetic receiver and the full call begin at the same generated token.
        Assert.Equal(original.GetLocation().GetLineSpan().Span, generatedReceiver.GetLocation().GetMappedLineSpan().Span);
        AssertCopiedTokens(original, generated, authoredReceiver, generatedReceiver);
    }

    private static void AssertCopiedTokens(ExpressionSyntax original, ExpressionSyntax generated,
        ExpressionSyntax? originalReceiver = null, ExpressionSyntax? generatedReceiver = null)
    {
        var originalCall = Assert.IsType<InvocationExpressionSyntax>(original);
        var generatedCall = Assert.IsType<InvocationExpressionSyntax>(generated);
        var originalEdits = new List<ExpressionSyntax>();
        var generatedEdits = new List<ExpressionSyntax>();
        if (originalReceiver is not null)
        {
            originalEdits.Add(originalReceiver);
            generatedEdits.Add(generatedReceiver!);
        }
        foreach (var (authored, copy) in originalCall.ArgumentList.Arguments.Zip(generatedCall.ArgumentList.Arguments))
        {
            if (copy.Expression is IdentifierNameSyntax name && name.Identifier.ValueText.StartsWith("__", StringComparison.Ordinal))
            {
                originalEdits.Add(authored.Expression);
                generatedEdits.Add(copy.Expression);
            }
        }
        var edits = originalEdits.Zip(generatedEdits).ToArray();
        var segmented = edits.Any(static edit =>
        {
            var span = edit.First.GetLocation().GetLineSpan();
            return edit.Second.Span.Length > edit.First.Span.Length || span.StartLinePosition.Line != span.EndLinePosition.Line;
        });
        foreach (var (authored, replacement) in edits)
        {
            var authoredSpan = authored.GetLocation().GetLineSpan();
            var expected = authoredSpan.Span;
            if (!segmented)
            {
                expected = new(authoredSpan.StartLinePosition,
                    new(authoredSpan.StartLinePosition.Line, authoredSpan.StartLinePosition.Character + replacement.Span.Length));
            }
            else if (replacement.SpanStart == generatedCall.SpanStart)
            {
                expected = originalCall.GetLocation().GetLineSpan().Span;
            }
            var actual = replacement.GetLocation().GetMappedLineSpan();
            Assert.Equal((authoredSpan.Path, expected), (actual.Path, actual.Span));
        }

        var sourceTokens = TokensOutsideEdits(originalCall, originalEdits);
        var copiedTokens = TokensOutsideEdits(generatedCall, generatedEdits);
        Assert.Equal(sourceTokens.Select(static token => token.Text), copiedTokens.Select(static token => token.Text));
        foreach (var (authored, copy) in sourceTokens.Zip(copiedTokens))
        {
            var actual = copy.GetLocation().GetMappedLineSpan();
            // With the fallback directive, the first token owns the whole-expression span.
            var expected = copy.SpanStart == generatedCall.SpanStart && actual.Span == originalCall.GetLocation().GetLineSpan().Span
                ? originalCall.GetLocation().GetLineSpan()
                : authored.GetLocation().GetLineSpan();
            Assert.Equal((expected.Path, expected.Span), (actual.Path, actual.Span));
        }

        static SyntaxToken[] TokensOutsideEdits(InvocationExpressionSyntax call, List<ExpressionSyntax> edits)
            => call.DescendantTokens().Where(token => !edits.Any(edit => edit.Span.Contains(token.Span))).ToArray();
    }
}
