using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PragmaWarningTests
{
    [Theory]
    [InlineData("#pragma warning disable CS8602", "#pragma warning restore CS8602")]
    [InlineData("#pragma warning disable 8602", "#pragma warning restore 8602")]
    [InlineData("#pragma warning disable", "#pragma warning restore")]
    [InlineData("#pragma warning disable CS8602\n#pragma warning disable CS8604\n#pragma warning restore CS8604", "#pragma warning restore CS8602")]
    [InlineData("#pragma warning disable\n#pragma warning restore CS8604", "#pragma warning restore")]
    public void Generate_Should_HonourThePragma_When_ACopiedExpressionIsSuppressed(string before, string after)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            [Step] public partial record Value(int X) { private int Execute() => X; }
            [Step] public partial record Pipeline
            {
                private static string? MaybeNull(int x) => x > 0 ? null : "ok";
            {{before}}
                private IStep<int> Execute() => new Value(3).Map(x => MaybeNull(x).Length);
            {{after}}
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("#pragma warning disable CS8604")]
    [InlineData("#pragma warning disable CS8602\n#pragma warning restore 8602")]
    [InlineData("#pragma warning disable CS8602\n#pragma warning restore")]
    [InlineData("#pragma warning disable\n#pragma warning restore CS8602")]
    [InlineData("#if NEVER\n#pragma warning disable CS8602\n#endif")]
    public void Generate_Should_KeepTheMappedWarning_When_TheAuthoredWarningIsNotSuppressed(string directives)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            [Step] public partial record Value(int X) { private int Execute() => X; }
            [Step] public partial record Pipeline
            {
                private static string? MaybeNull(int x) => x > 0 ? null : "ok";
            {{directives}}
                private IStep<int> Execute() => new Value(3).Map(x => { return MaybeNull(x).Length; });
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));
        var tree = test.Compilation.SyntaxTrees.Single();

        // act
        var run = test.Run();
        var errors = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(2, errors.Length);
        var authored = Assert.Single(errors, diagnostic => diagnostic.Location.SourceTree == tree);
        var copied = Assert.Single(errors, diagnostic => diagnostic.Location.SourceTree != tree);
        Assert.Equal("CS8602", authored.Id);
        Assert.Equal(authored.Id, copied.Id);
        Assert.Equal(authored.Location.GetMappedLineSpan().Path, copied.Location.GetMappedLineSpan().Path);
        Assert.Equal(authored.Location.GetMappedLineSpan().Span, copied.Location.GetMappedLineSpan().Span);
    }

    [Fact]
    public async Task Generate_Should_ReapplyTheHeader_When_AHelperRestoresAllWarnings()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            public sealed record Missing;
            public static partial class S
            {
                [Step] public partial record Value<T>(T X) { private T Execute() => X; }
                [Step] public partial record Load(int X)
                {
                    private Result<int> Execute() => X == 0 ? Flow.Error(new Missing()) : Flow.Ok(X);
                }
            }
            [Step] public partial record Pipeline
            {
            #nullable disable annotations
            #pragma warning disable
            #pragma warning restore CS8602
                private IStep<int> Execute() => S.Load(1)
                    .OrElse(error => error switch { Missing => S.Load(2), _ => error })
                    .Then(_ => S.Value<string?>("ok"))
                    .Map(s => { return s?.Length ?? 0; });
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("#pragma warning disable CS0618", "Old(x)")]
    [InlineData("#pragma warning disable\n#pragma warning enable CS8602", "MaybeNull(x).Length")]
    public void Generate_Should_HonourTheParsedPragma_When_AWarningIsSuppressed(string pragmas, string projection)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System;
            using Foam;
            [Step] public partial record Value(int X) { private int Execute() => X; }
            [Step] public partial record Pipeline
            {
                [Obsolete("Use the replacement.")] private static int Old(int x) => x;
                private static string? MaybeNull(int x) => x == 0 ? null : "ok";
            {{pragmas}}
                private IStep<int> Execute() => new Value(3).Map(x => {{projection}});
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("[Obsolete]", "CS0612")]
    [InlineData("[Obsolete(\"old\")]", "CS0618")]
    public void Generate_Should_SilencePlumbing_When_AnObsoleteStepIsComposedUnderAPragma(string attribute, string id)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System;
            using Foam;
            public static partial class S
            {
                {{attribute}}
                [Step] public partial record Old(int X) { private int Execute() => X; }
            }
            [Step] public partial record Pipeline
            {
            #pragma warning disable {{id}}
                private IStep<int> Execute() => new S.Old(3).Map(x => x + 1).Then(x => S.Old(x));
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("")]
    [InlineData("#pragma warning disable\n#pragma warning restore CS0618")]
    public void Generate_Should_KeepOnlyAuthoredAndCopiedWarnings_When_ObsoleteWarningsAreEnabled(string pragma)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System;
            using Foam;
            [Obsolete("old")]
            [Step] public partial record Old(int X) { private int Execute() => X; }
            [Step] public partial record Pipeline
            {
                [Obsolete("twice")] private static int Twice(int x) => x + x;
            {{pragma}}
                private IStep<int> Execute() => new Old(3).Map(x => Twice(x));
            }
            """);

        // act
        var run = test.Run();
        var warnings = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Id == "CS0618").ToArray();

        // assert
        Assert.Equal(4, warnings.Length);
        var authored = warnings.Where(warning => warning.Location.SourceTree == test.Compilation.SyntaxTrees.Single());
        var copied = warnings.Where(warning => warning.Location.GetMappedLineSpan().HasMappedPath);
        Assert.Equal(authored.Select(warning => warning.Location.GetMappedLineSpan().Span).OrderBy(span => span.Start),
            copied.Select(warning => warning.Location.GetMappedLineSpan().Span).OrderBy(span => span.Start));
    }

    // Guard: a targeted restore must not enable a generated-only header warning in the copy.
    [Fact]
    public void Generate_Should_ExcludeHeaderIds_When_AHelperRestoresTargetedWarnings()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            [Step] public partial record Value(int X) { private int Execute() => X; }
            [Step] public partial record Pipeline
            {
            #nullable disable annotations
            #pragma warning disable
            #pragma warning restore CS8669, CS8602
                private IStep<int> Execute() => new Value(3).Map(x => { string? label = null; return label?.Length ?? x; });
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var plan = Assert.Single(run.Result.GeneratedSources, static source => source.HintName.Contains("PlanNodes"));
        Assert.Contains("#pragma warning restore CS8602\n", plan.SourceText.ToString());
        Assert.DoesNotContain("#pragma warning restore CS8602, CS8669", plan.SourceText.ToString());
    }

    [Fact]
    public void Generate_Should_HonourThePragma_When_AMapErrorArmValueIsSuppressed()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            public sealed record Missing(string? Detail);
            public sealed record Gone(int Length);
            [Step] public partial record Read { private Result<int> Execute() => Flow.Error(new Missing(null)); }
            [Step] public partial record Report
            {
            #pragma warning disable CS8602
                private IStep<int> Execute() => new Read().MapError(error => error switch
                {
                    Missing missing => new Gone(missing.Detail.Length),
                    _ => error
                });
            #pragma warning restore CS8602
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var plan = Assert.Single(run.Result.GeneratedSources, static source => source.HintName.Contains("PlanNodes"));
        Assert.Contains("new Gone(missing.Detail.Length)", plan.SourceText.ToString());
    }

    [Fact]
    public void Generate_Should_UpdateTheMappedWarning_When_OnlyThePragmaChanges()
    {
        // arrange
        const string source = """
            using Foam;
            [Step] public partial record Value(int X) { private int Execute() => X; }
            [Step] public partial record Pipeline
            {
                private static string? MaybeNull(int x) => x > 0 ? null : "ok";
            #pragma warning disable CS8602
                private IStep<int> Execute() => new Value(3).Map(x => MaybeNull(x).Length);
            }
            """;
        var test = new CompilationTest(source);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));
        var first = test.Run();
        test.Replace("Steps.cs", source.Replace("disable", "restore", StringComparison.Ordinal));

        // act
        var edited = test.Run();

        // assert
        first.AssertValid();
        Assert.Empty(edited.GeneratorDiagnostics);
        var warnings = edited.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Id == "CS8602").ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.Single(warnings, diagnostic => diagnostic.Location.SourceTree == test.Compilation.SyntaxTrees.Single());
    }

    [Fact]
    public async Task Analyze_Should_ReportFactoryMismatch_When_AWarningPragmaPrecedesTheMappedCall()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static App.SExtensions;
            namespace App;
            public static partial class S
            {
                [Step] public sealed partial record Load(int Id)
                {
                    private Result<int> Execute() => Flow.Ok(Id);
                }
            }
            [Step] public sealed partial record Pipeline
            {
                private static S.Load Load(int id) => new(id + 1);
            #pragma warning disable CS8602
                private IStep<int> Execute() => Load(1);
            }
            """);
        var run = test.Run();

        // act
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var plan = Assert.Single(run.Result.GeneratedSources, static source => source.HintName.Contains("PlanNodes"));
        Assert.Contains("#pragma warning disable CS8602\n#nullable enable warnings\n#line (", plan.SourceText.ToString());
        var issue = Assert.Single(diagnostics, static diagnostic => diagnostic.Id == "FOAM206");
        var tree = test.Compilation.SyntaxTrees.Single();
        Assert.Same(tree, issue.Location.SourceTree);
        Assert.Equal("Load", tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#pragma warning disable CS8714")]
    public void Generate_Should_NotAddNullableWarnings_When_ProvideCapturesAMaybeNullResource(string pragma)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            [Step] public partial record Value(int X) { private int Execute() => X; }
            [Step] public partial record Pipeline
            {
                private static string? MaybeNull(int x) => x > 0 ? null : "ok";
            {{pragma}}
                private IStep<int> Execute() => new Value(3)
                    .Then(x => Flow.Provide(new Value(x), MaybeNull(x)));
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var errors = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        if (pragma.Length == 0)
        {
            var authored = Assert.Single(errors);
            Assert.Equal("CS8714", authored.Id);
            Assert.Same(test.Compilation.SyntaxTrees.Single(), authored.Location.SourceTree);
        }
        else
        {
            Assert.Empty(errors);
        }
    }
}
