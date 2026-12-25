using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

public sealed class DiagnosticSuppressionTests
{
    [Fact]
    public async Task Generate_Should_ReportOnlyTheDeclarationError_When_ThreeCompositionsCallAnInvalidLeaf()
    {
        // arrange
        var compilation = new CompilationTest(
            """
            using Foam;
            using static App.Steps;
            namespace App;

            [Step] public sealed record Broken(int Id)
            {
                private Result<int> Execute() => Flow.Ok(Id);
            }

            [Step] public sealed partial record First(int Id)
            {
                private IStep<int> Execute() => Broken(Id);
            }

            [Step] public sealed partial record Second(int Id)
            {
                private IStep<int> Execute() => Steps.Broken(Id);
            }

            [Step] public sealed partial record Third(int Id)
            {
                private IStep<int> Execute() => new Broken(Id);
            }
            """);

        // act
        var result = await compilation.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM101", Assert.Single(result).Id);
    }

    [Theory]
    [InlineData("from x in Steps.Broken() select x + 1")]
    [InlineData("Steps.Broken().Map(x => x + 1)")]
    [InlineData("Steps.Broken().Then(x => Flow.Ok(x + 1))")]
    public async Task Generate_Should_ReportOnlyTheDeclarationError_When_ACompositionConsumesAnInvalidResult(
        string expression)
    {
        // arrange
        var compilation = new CompilationTest(
            $$"""
            using Foam;
            [Step] public sealed record Broken
            {
                private Result<int> Execute() => Flow.Ok(1);
            }
            [Step] public sealed partial record Caller
            {
                private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var result = await compilation.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM101", Assert.Single(result).Id);
    }

    [Fact]
    public async Task Generate_Should_RecheckRecovery_When_TheDeclarationIsRepaired()
    {
        // arrange
        const string leaf = """
            using Foam;
            [Step] public sealed record Broken
            {
                private Result<int> Execute() => Flow.Error("blocked");
            }
            """;
        var compilation = new CompilationTest(
            """
            using Foam;
            public sealed record Missing;
            [Step] public sealed partial record Middle
            {
                private IStep<int> Execute() => Steps.Broken();
            }
            [Step] public sealed partial record Caller
            {
                private IStep<int> Execute() => Steps.Middle().OrElse(failure => failure switch { Missing => Flow.Ok(0), _ => failure });
            }
            """);
        compilation.Add(leaf, "Leaf.cs");

        // act
        var broken = await compilation.Run().AnalyzeAsync();
        compilation.Replace(
            "Leaf.cs",
            leaf.Replace("sealed record", "sealed partial record", StringComparison.Ordinal));
        var repaired = compilation.Run();

        // assert
        Assert.Equal("FOAM101", Assert.Single(broken).Id);
        Assert.Empty(await repaired.AnalyzeAsync());
        Assert.Contains(
            repaired.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Id == "CS8121" && issue.Location.GetMappedLineSpan().Path == "Steps.cs");
    }

    [Fact]
    public async Task Generate_Should_RecheckConditions_When_TheDeclarationIsRepaired()
    {
        // arrange
        const string leaf = """
            using Foam;
            [Step] public sealed record Broken
            {
                private Result<int> Execute() => Flow.Ok(1);
            }
            """;
        var compilation = new CompilationTest(
            """
            using Foam;
            public sealed record Positive;
            [Step] public sealed partial record Middle
            {
                [return: Post<Positive>]
                private IStep<int> Execute() => Steps.Broken();
            }
            [Step] public sealed partial record Read([Pre<Positive>] int Value)
            {
                private Result<int> Execute() => Flow.Ok(Value);
            }
            [Step] public sealed partial record Caller
            {
                private IStep<int> Execute() => Steps.Middle().Then(value => Steps.Read(value));
            }
            """);
        compilation.Add(leaf, "Leaf.cs");

        // act
        var broken = await compilation.Run().AnalyzeAsync();
        compilation.Replace(
            "Leaf.cs",
            leaf.Replace("sealed record", "sealed partial record", StringComparison.Ordinal));
        var repaired = await compilation.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM101", Assert.Single(broken).Id);
        Assert.Equal(["FOAM402", "FOAM401"], repaired.Select(diagnostic => diagnostic.Id));
    }

    [Fact]
    public async Task Generate_Should_ReportOnlyTheDeclarationError_When_AnInvalidWrapperReceivesTheChild()
    {
        // arrange
        var compilation = new CompilationTest(
            """
            using Foam;
            [Step] public sealed record Broken(IStep<int> Next)
            {
                private IStep<int> Execute() => Next;
            }
            [Step] public sealed partial record Caller(IStep<int> Next)
            {
                private IStep<int> Execute() => Steps.Broken(Next);
            }
            """);

        // act
        var result = await compilation.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM101", Assert.Single(result).Id);
    }

    [Fact]
    public async Task Generate_Should_ReportIndependentDiagnostics_When_ACompositionCallsAnInvalidLeaf()
    {
        // arrange
        var compilation = new CompilationTest(
            """
            using Foam;
            [Step] public sealed record Broken
            {
                private Result<int> Execute() => Flow.Ok(1);
            }
            [Step] public sealed partial record Caller(bool Flag)
            {
                private IStep<int> Execute() => Flag ? Steps.Broken().OrElse(Flow.Ok(0)) : Unknown();
            }
            """);

        // act
        var result = await compilation.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM101", "FOAM304", "FOAM210"], result.Select(diagnostic => diagnostic.Id));
        Assert.Equal(DiagnosticSeverity.Warning, result[1].Severity);
    }

    [Theory]
    [InlineData(ReportDiagnostic.Suppress)]
    [InlineData(ReportDiagnostic.Warn)]
    public async Task Generate_Should_ReportTheCallError_When_TheDeclarationDoesNotReportAnError(
        ReportDiagnostic severity)
    {
        // arrange
        var compilation = new CompilationTest(
            """
            using Foam;
            [Step] public sealed record Broken
            {
                private Result<int> Execute() => Flow.Ok(1);
            }
            [Step] public sealed partial record Caller
            {
                private IStep<int> Execute() => Steps.Broken();
            }
            """);
        compilation.SetOptions(
            compilation.Compilation.Options.WithSpecificDiagnosticOptions(
                compilation.Compilation.Options.SpecificDiagnosticOptions.SetItem("FOAM101", severity)));

        // act
        var result = await compilation.Run().AnalyzeAsync();

        // assert
        var error = Assert.Single(
            result,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", error.Id);
        Assert.Equal(
            severity == ReportDiagnostic.Warn,
            result.Any(diagnostic => diagnostic.Id == "FOAM101"));
    }

    // Baseline guards: the default and explicit error rows already suppress the dependent call error.
    [Theory]
    [InlineData(ReportDiagnostic.Default, false, ReportDiagnostic.Error)]
    [InlineData(ReportDiagnostic.Error, false, ReportDiagnostic.Error)]
    [InlineData(ReportDiagnostic.Warn, false, ReportDiagnostic.Warn)]
    [InlineData(ReportDiagnostic.Suppress, false, ReportDiagnostic.Suppress)]
    [InlineData(ReportDiagnostic.Warn, true, ReportDiagnostic.Suppress)]
    public void Generate_Should_GateOnTheReportedSeverity_When_AFileSettingChangesIt(
        ReportDiagnostic setting,
        bool pragma,
        ReportDiagnostic expected)
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using Mocha.Mediator;
            using static Foam.Flow;

            [Step] public sealed partial record Caller : IQuery<int>
            {
                private IStep<int> Execute() => Steps.Broken(Ok(1));
            }
            """,
            withMocha: true);
        // An invalid wrapper cannot supply a factory, even when its signature error is suppressed.
        // Isolate FOAM601 as the error that can account for the missing dependency.
        test.Add(
            (pragma ? "#pragma warning disable FOAM601\n" : "")
                + """
                using Foam;
                using Mocha.Mediator;
                using static Foam.Flow;

                [Step] public sealed partial record Broken(IStep<int> Child) : IQuery<string>
                {
                    private Result<int> Execute() => Ok(1);
                }
                """,
            "Authored.cs");
        test.SetOptions(
            test.Compilation.Options.WithSpecificDiagnosticOptions(
                    test.Compilation.Options.SpecificDiagnosticOptions.SetItem("FOAM505", ReportDiagnostic.Suppress))
                .WithSyntaxTreeOptionsProvider(new ConfiguredSeverity("FOAM601", setting, "Authored.cs")));

        // act
        var run = RunGenerator(test);

        // assert
        AssertFileSeverity(run, "FOAM601", expected);
        var errors = run.GeneratorDiagnostics.Where(static diagnostic =>
            diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.IsSuppressed
        );
        var originHasError = expected == ReportDiagnostic.Error;
        Assert.Equal(originHasError ? "FOAM601" : "FOAM201", Assert.Single(errors).Id);
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            static source => source.HintName == "Foam.PlanNodes.Caller.0.g.cs");
        Assert.Null(run.Output.GetTypeByMetadataName("Broken+Handler"));
        // If FOAM601 is not an error, Caller has its own FOAM201 and still cannot publish a handler.
        Assert.Null(run.Output.GetTypeByMetadataName("Caller+Handler"));
    }

    // Baseline guard: FOAM507 reports after analysis and is not a plan binding error.
    [Theory]
    [InlineData(ReportDiagnostic.Error, false, ReportDiagnostic.Error)]
    [InlineData(ReportDiagnostic.Warn, false, ReportDiagnostic.Warn)]
    [InlineData(ReportDiagnostic.Suppress, false, ReportDiagnostic.Suppress)]
    [InlineData(ReportDiagnostic.Warn, true, ReportDiagnostic.Suppress)]
    public void Generate_Should_KeepTheWrapperPlan_When_OnlyFOAM507SeverityChanges(
        ReportDiagnostic setting,
        bool pragma,
        ReportDiagnostic expected)
    {
        // arrange
        var test = new CompilationTest("");
        test.Add(
            (pragma ? "#pragma warning disable FOAM507\n" : "")
                + """
                using Foam;

                [Step] public sealed partial record Wrap(IStep<int> Child)
                {
                    private IStep<int> Execute() => Child.MapError(e => e switch { string => e, _ => new object() });
                }
                """,
            "Authored.cs");
        test.SetOptions(
            test.Compilation.Options.WithSyntaxTreeOptionsProvider(
                new ConfiguredSeverity("FOAM507", setting, "Authored.cs")));

        // act
        var run = test.Run();

        // assert
        AssertFileSeverity(run, "FOAM507", expected);
        Assert.Contains(run.Result.GeneratedSources, static source => source.HintName == "Foam.PlanNodes.Wrap.0.g.cs");
    }

    [Theory]
    [MemberData(nameof(SafetyErrorSettings))]
    public void Generate_Should_KeepTheError_When_TheProjectConfiguresASafetyErrorAway(string id, string setting)
    {
        // arrange
        var test = CreateUnsafeProject(id, setting);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal((id, DiagnosticSeverity.Error, false), (issue.Id, issue.Severity, issue.IsSuppressed));
        Assert.Contains(WellKnownDiagnosticTags.NotConfigurable, issue.Descriptor.CustomTags);
        // Nothing else stops the build of this project.
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("FOAM401")]
    [InlineData("FOAM403")]
    [InlineData("FOAM501")]
    public void Link_Should_FailTheLibrary_When_ItHidesAnUnsafeCallFromItsCallers(string id)
    {
        // arrange
        var library = CreateUnsafeProject(id, "NoWarn");

        // act
        var built = library.Run();
        var caller = new CompilationTest(
            """
            using Foam;
            namespace Other;
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => App.Steps.Go(Id);
            }
            """,
            "Other",
            EmitContracts());
        caller.AddReference(built.EmitReference());

        // assert
        // The unsafe call is inside of the library, so only the library can report it.
        var issue = Assert.Single(built.GeneratorDiagnostics);
        Assert.Equal((id, DiagnosticSeverity.Error, false), (issue.Id, issue.Severity, issue.IsSuppressed));
        Assert.Empty(caller.Run().GeneratorDiagnostics);
    }

    public static MatrixTheoryData<string, string> SafetyErrorSettings()
        => new(
            ["FOAM401", "FOAM402", "FOAM403", "FOAM404", "FOAM501"],
            ["NoWarn", "warning", "globalconfig none", "globalconfig warning", "editorconfig", "pragma"]);

    private static CompilationTest CreateUnsafeProject(string id, string setting)
    {
        var step = id switch
        {
            "FOAM401" => "Go(int Id) { private IStep<string> Execute() => Load(Id).Then(i => Write(i)); }",
            "FOAM402" => "Go([Post<Writable>] Item Item) { private IStep<Unit> Execute() => Ok(); }",
            "FOAM403" => "Go(int Id) { private IStep<string> Execute() => Load(Id).Then(i => Audit(i)); }",
            "FOAM404" => "Go(int Id) { private IStep<Unit> Execute() => CanWrite(new Item(Id)); }",
            _ => "Go(int Id) { private IStep<string> Execute() => Save(Id); }"
        };
        var test = new CompilationTest(
            (setting == "pragma" ? $"#pragma warning disable {id}\n" : "")
                + $$"""
                using Foam;
                using Contracts;
                using static Foam.Flow;
                using static Contracts.Steps;
                namespace App;
                [Step] public sealed partial record {{step}}
                """,
            "App",
            EmitContracts());
        var options = test.Compilation.Options;
        test.SetOptions(
            setting switch
            {
                "NoWarn" => options.WithSpecificDiagnosticOptions([new(id, ReportDiagnostic.Suppress)]),
                "warning" => options.WithSpecificDiagnosticOptions([new(id, ReportDiagnostic.Warn)]),
                "globalconfig none" => options.WithSyntaxTreeOptionsProvider(
                    new ConfiguredSeverity(id, ReportDiagnostic.Suppress, file: null)),
                "globalconfig warning" => options.WithSyntaxTreeOptionsProvider(
                    new ConfiguredSeverity(id, ReportDiagnostic.Warn, file: null)),
                "editorconfig" => options.WithSyntaxTreeOptionsProvider(
                    new ConfiguredSeverity(id, ReportDiagnostic.Suppress, "Steps.cs")),
                _ => options
            });
        return test;
    }

    private static MetadataReference EmitContracts()
        => new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Contracts;
            public sealed record Item(int Id);
            public sealed record Denied(int Id);
            public sealed class Writable;
            public sealed class Audited;
            public sealed class TransactionScope;
            [Step] public readonly partial record struct Load(int Id) { private Item Execute() => new(Id); }
            [Step] public readonly partial record struct CanWrite([Proves<Writable>] Item Item)
            {
                private Result<Unit> Execute() => Item.Id == 1 ? Ok() : Error(new Denied(Item.Id));
            }
            [Step] public readonly partial record struct Write([Pre<Writable>] Item Item)
            {
                private string Execute() => "written";
            }
            [Step] public readonly partial record struct Audit([Pre<Audited>] Item Item)
            {
                private string Execute() => "audited";
            }
            [Step, Pre<TransactionScope>] public readonly partial record struct Save(int Id)
            {
                private string Execute() => "saved";
            }
            """,
            "Contracts").Run().EmitReference();

    private static void AssertFileSeverity(RunResult run, string id, ReportDiagnostic expected)
    {
        var reported = run.GeneratorDiagnostics.Where(diagnostic => diagnostic.Id == id && !diagnostic.IsSuppressed);
        if (expected == ReportDiagnostic.Suppress)
        {
            Assert.Empty(reported);
            return;
        }

        var issue = Assert.Single(reported);
        Assert.Equal(
            expected == ReportDiagnostic.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
            issue.Severity);
        Assert.Equal("Authored.cs", issue.Location.SourceTree?.FilePath);
    }

    private static RunResult RunGenerator(CompilationTest test)
    {
        // Observe whether the caller reports its own error without the test harness checking that first.
        var driver = CSharpGeneratorDriver
            .Create(new FoamGenerator())
            .WithUpdatedParseOptions((CSharpParseOptions)test.Compilation.SyntaxTrees.First().Options);
        var run = driver
            .RunGeneratorsAndUpdateCompilation(
                test.Compilation,
                out var output,
                out var diagnostics,
                TestContext.Current.CancellationToken)
            .GetRunResult()
            .Results.Single();
        Assert.Null(run.Exception);
        return new(test.Compilation, (CSharpCompilation)output, run, diagnostics);
    }

    // Without a file, the setting applies to the project, as in a .globalconfig.
    private sealed class ConfiguredSeverity(string id, ReportDiagnostic setting, string? file)
        : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken)
            => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(
            SyntaxTree tree,
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = setting;
            return setting != ReportDiagnostic.Default && tree.FilePath == file && diagnosticId == id;
        }

        public override bool TryGetGlobalDiagnosticValue(
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = setting;
            return file is null && diagnosticId == id;
        }
    }
}
