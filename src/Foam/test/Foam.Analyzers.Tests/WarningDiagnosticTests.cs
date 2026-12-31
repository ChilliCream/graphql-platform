using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class WarningDiagnosticTests
{
    private const string Source = """
        using Foam;
        using static Foam.Flow;
        using static App.SExtensions;

        namespace App;

        public sealed record Missing<T>(T Id);
        public sealed record Locked;

        public static partial class S
        {
            [Step] public readonly partial record struct Load(int Id)
            {
                private Result<int> Execute() => Ok(Id);
            }

            [Step] public readonly partial record struct LoadName(int Id)
            {
                private Result<string> Execute() => Ok(Id.ToString());
            }

            [Step] public readonly partial record struct Find(int Id)
            {
                private Result<int> Execute() => Id < 0 ? Error(new Missing<int>(Id)) : Ok(Id);
            }

            [Step] public readonly partial record struct Lookup(int Id)
            {
                private Result<int> Execute() => Id switch
                {
                    0 => Error(new Missing<int>(Id)),
                    1 => Error(new Locked()),
                    _ => Ok(Id)
                };
            }
        }

        """;

    [Fact]
    public async Task Analyze_Should_KeepAuthoredNames_When_FluentDiscardIsInsideAMultilineQuery()
    {
        // arrange
        const string body = """
            from id in Load(Id)
            from loaded in Load(id).Do(
                value => Load(value + id))
            select loaded
            """;
        const string fix = "Load(id).Then(value => Load(value + id))";
        var test = Create(body);

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM208", warning.Id);
        Assert.Equal(
            "'Load(id).Do(value => Load(value + id))' discards a success value in 'App.Read'. "
                + "'value => Load(value + id)' returns 'int'. "
                + $"Pass that value to the rest of the composition: '{fix}'. "
                + Docs("FOAM208"),
            warning.GetMessage());
        var replacement = Assert.IsType<string>(warning.Properties["foam.fix"]);
        Assert.Equal(fix, replacement);
        Create($$"""
            from id in Load(Id)
            from loaded in {{replacement}}
            select loaded
            """).Run().AssertValid();
    }

    [Fact]
    public async Task Analyze_Should_KeepDiscardFix_When_TheResultReferenceTypeIsUnchanged()
    {
        // arrange
        var test = Create("LoadName(Id).Do(name => LoadName(name.Length))", "string");

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM208", warning.Id);
        var replacement = Assert.IsType<string>(warning.Properties["foam.fix"]);
        Assert.Equal("LoadName(Id).Then(name => LoadName(name.Length))", replacement);
        Create(replacement, "string").Run().AssertValid();
    }

    [Theory]
    [InlineData("LoadName(Id).Do(name => Load(name.Length))", "name => Load(name.Length)")]
    public async Task Analyze_Should_OmitDiscardFix_When_KeepingTheValueChangesTheResultType(string body, string operand)
    {
        // arrange
        var test = Create(body, "string");

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM208", warning.Id);
        Assert.Equal($"'{body}' discards a success value in 'App.Read'. '{operand}' returns 'int'. "
            + Docs("FOAM208"), warning.GetMessage());
        Assert.Equal("", warning.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData("Find(Id).OrElse(Load(2))", "Find(Id)", "Load(2)", "App.Missing<System.Int32>",
        "Find(Id).OrElse(error => error switch { global::App.Missing<global::System.Int32> => Load(2), _ => error })")]
    [InlineData("Find(Id).Then(error => Find(error).OrElse(Load(error)))", "Find(error)", "Load(error)", "App.Missing<System.Int32>",
        "Find(error).OrElse(error1 => error1 switch { global::App.Missing<global::System.Int32> => Load(error), _ => error1 })")]
    [InlineData("from id in Find(Id) from value in Find(id).OrElse(Load(id)) select value", "Find(id)", "Load(id)", "App.Missing<System.Int32>",
        "Find(id).OrElse(error => error switch { global::App.Missing<global::System.Int32> => Load(id), _ => error })")]
    [InlineData("Lookup(Id).OrElse(Load(2))", "Lookup(Id)", "Load(2)", "App.Locked, App.Missing<System.Int32>",
        "Lookup(Id).OrElse(error => error switch { global::App.Locked => Load(2), _ => error })", "Lookup(Id).OrElse(error => error switch { global::App.Missing<global::System.Int32> => Load(2), _ => error })")]
    public async Task Generate_Should_NameEveryTypedAlternative_When_AnUntypedFallbackCanRun(
        string body, string source, string fallback, string errors, string firstFix, string? secondFix = null)
    {
        // arrange
        var test = Create(body);

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Equal("FOAM304", warning.Id);
        var choices = secondFix is null ? $"'{firstFix}'" : $"'{firstFix}' or '{secondFix}'";
        Assert.Equal($"Fallback '{fallback}' in 'App.Read' handles every declared error. '{source}' can produce '{errors}'. "
            + $"Select one intended error with a switch arm: {choices}. Do not recover unrelated errors by default. "
            + Docs("FOAM304"), warning.GetMessage());
        Assert.Equal("App.Read", warning.Properties["foam.step"]);
        Assert.Equal(secondFix is null ? firstFix : "", warning.Properties["foam.fix"]);
        Assert.Equal("", warning.Properties["foam.candidates"]);
        var original = $"{source}.OrElse({fallback})";
        Create(body.Replace(original, firstFix, StringComparison.Ordinal)).Run().AssertValid();
        if (secondFix is not null)
        {
            Create(body.Replace(original, secondFix, StringComparison.Ordinal)).Run().AssertValid();
        }
    }

    [Fact]
    public async Task Generate_Should_KeepTheFixOnOneLine_When_TheRecoveryReceiverSpansMultipleLines()
    {
        // arrange
        const string body = """
            Find(Id)
                .Then(id => Find(id))
                .OrElse(Load(2))
            """;
        const string fix = "Find(Id).Then(id => Find(id)).OrElse(error => error switch { global::App.Missing<global::System.Int32> => Load(2), _ => error })";
        var test = Create(body);

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM304", warning.Id);
        Assert.Equal(
            "Fallback 'Load(2)' in 'App.Read' handles every declared error. "
                + "'Find(Id).Then(id => Find(id))' can produce 'App.Missing<System.Int32>'. "
                + $"Select one intended error with a switch arm: '{fix}'. Do not recover unrelated errors by default. "
                + Docs("FOAM304"),
            warning.GetMessage());
        Assert.Equal(fix, warning.Properties["foam.fix"]);
        Create(fix).Run().AssertValid();
    }

    private static CompilationTest Create(string body, string type = "int") => new(Source + $$"""
        [Step] public partial record Read(int Id)
        {
            private IStep<{{type}}> Execute() => {{body}};
        }
        """);

    private static string Docs(string id)
        => $"See https://chillicream.com/docs/foam/diagnostics/{id.ToLowerInvariant()} or docs/diagnostics/{id.ToLowerInvariant()}.md in the Foam package.";
}
