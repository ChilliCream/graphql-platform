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
            using static App.SExtensions;
            namespace App;

            public static partial class S
            {
                [Step] public sealed record Broken(int Id)
                {
                    private Result<int> Execute() => Flow.Ok(Id);
                }
            }

            [Step] public sealed partial record First(int Id)
            {
                private IStep<int> Execute() => Broken(Id);
            }

            [Step] public sealed partial record Second(int Id)
            {
                private IStep<int> Execute() => S.Broken(Id);
            }

            [Step] public sealed partial record Third(int Id)
            {
                private IStep<int> Execute() => new S.Broken(Id);
            }
            """);

        // act
        var result = await compilation.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM101", Assert.Single(result).Id);
    }

    [Theory]
    [InlineData("from x in S.Broken() select x + 1")]
    [InlineData("S.Broken().Map(x => x + 1)")]
    [InlineData("S.Broken().Then(x => Flow.Ok(x + 1))")]
    public async Task Generate_Should_ReportOnlyTheDeclarationError_When_ACompositionConsumesAnInvalidResult(
        string expression)
    {
        // arrange
        var compilation = new CompilationTest(
            $$"""
            using Foam;
            public static partial class S
            {
                [Step] public sealed record Broken
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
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
            public static partial class S
            {
                [Step] public sealed record Broken
                {
                    private Result<int> Execute() => Flow.Error("blocked");
                }
            }
            """;
        var compilation = new CompilationTest(
            """
            using Foam;
            public sealed record Missing;
            public static partial class S
            {
                [Step] public sealed partial record Middle
                {
                    private IStep<int> Execute() => S.Broken();
                }
            }
            [Step] public sealed partial record Caller
            {
                private IStep<int> Execute() => S.Middle().OrElse(failure => failure switch { Missing => Flow.Ok(0), _ => failure });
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
            public static partial class S
            {
                [Step] public sealed record Broken
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
            }
            """;
        var compilation = new CompilationTest(
            """
            using Foam;
            public sealed record Positive;
            public static partial class S
            {
                [Step] public sealed partial record Middle
                {
                    [return: Ensures<Positive>]
                    private IStep<int> Execute() => S.Broken();
                }
                [Step] public sealed partial record Read([Requires<Positive>] int Value)
                {
                    private Result<int> Execute() => Flow.Ok(Value);
                }
            }
            [Step] public sealed partial record Caller
            {
                private IStep<int> Execute() => S.Middle().Then(value => S.Read(value));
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
            public static partial class S
            {
                [Step] public sealed record Broken(IStep<int> Next)
                {
                    private IStep<int> Execute() => Next;
                }
            }
            [Step] public sealed partial record Caller(IStep<int> Next)
            {
                private IStep<int> Execute() => S.Broken(Next);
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
            public static partial class S
            {
                [Step] public sealed record Broken
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
            }
            [Step] public sealed partial record Caller(bool Flag)
            {
                private IStep<int> Execute() => Flag ? S.Broken().OrElse(Flow.Ok(0)) : Unknown();
            }
            """);

        // act
        var result = await compilation.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM101", "FOAM304", "FOAM210"], result.Select(diagnostic => diagnostic.Id));
        Assert.Equal(DiagnosticSeverity.Warning, result[1].Severity);
    }

    [Fact]
    public void Generate_Should_ReportOnlyTheErrorsOfTheCallee_When_ItIsAnInvalidWrapperAndMessage()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using Mocha.Mediator;
            using static Foam.Flow;

            [Step] public sealed partial record Caller : IQuery<int>
            {
                private IStep<int> Execute() => S.Broken(Ok(1));
            }
            """,
            withMocha: true);
        // An invalid wrapper cannot supply a factory.
        test.Add(
            """
            using Foam;
            using Mocha.Mediator;
            using static Foam.Flow;

            public static partial class S
            {
                [Step] public sealed partial record Broken(IStep<int> Child) : IQuery<string>
                {
                    private Result<int> Execute() => Ok(1);
                }
            }
            """,
            "Authored.cs");

        // act
        var run = RunGenerator(test);

        // assert
        Assert.Equal(["FOAM505", "FOAM601"], run.GeneratorDiagnostics.Select(static issue => issue.Id).Order());
        AssertAuthoredError(run, "FOAM601");
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            static source => source.HintName == "Foam.PlanNodes.Caller.0.g.cs");
        Assert.Null(run.Output.GetTypeByMetadataName("Broken+Handler"));
        Assert.Null(run.Output.GetTypeByMetadataName("Caller+Handler"));
    }

    // Baseline guard: FOAM507 reports after analysis and is not a plan binding error.
    [Fact]
    public void Generate_Should_KeepTheWrapperPlan_When_FOAM507IsTheOnlyError()
    {
        // arrange
        var test = new CompilationTest("");
        test.Add(
            """
            using Foam;

            [Step] public sealed partial record Wrap(IStep<int> Child)
            {
                private IStep<int> Execute() => Child.MapError(e => e switch { string => e, _ => new object() });
            }
            """,
            "Authored.cs");

        // act
        var run = test.Run();

        // assert
        AssertAuthoredError(run, "FOAM507");
        Assert.Contains(run.Result.GeneratedSources, static source => source.HintName == "Foam.PlanNodes.Wrap.0.g.cs");
    }

    [Theory]
    [MemberData(nameof(ErrorSettings))]
    [MemberData(nameof(ErrorAttributes))]
    [InlineData("FOAM205", "attribute on the assembly")]
    [InlineData("FOAM206", "attribute on the assembly")]
    [InlineData("FOAM209", "attribute on the assembly")]
    [InlineData("FOAM301", "attribute on the assembly")]
    [InlineData("FOAM504", "attribute on the assembly")]
    [InlineData("FOAM506", "attribute on the assembly")]
    public async Task Analyze_Should_KeepTheError_When_TheProjectTriesToHideIt(string id, string setting)
    {
        // arrange
        var test = CreateProject(id, setting);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal((id, DiagnosticSeverity.Error, false), (issue.Id, issue.Severity, issue.IsSuppressed));
        // Nothing else stops the build of this project.
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("default", DiagnosticSeverity.Warning, false)]
    [InlineData("error", DiagnosticSeverity.Error, false)]
    [InlineData("NoWarn", null, false)]
    [InlineData("globalconfig none", null, false)]
    [InlineData("editorconfig", null, false)]
    [InlineData("pragma", DiagnosticSeverity.Warning, true)]
    [InlineData("attribute on the assembly", DiagnosticSeverity.Warning, true)]
    [InlineData("error and attribute on the assembly", DiagnosticSeverity.Error, true)]
    public async Task Analyze_Should_FollowTheSetting_When_TheProjectConfiguresAWarning(
        string setting,
        DiagnosticSeverity? severity,
        bool isSuppressed)
    {
        // arrange
        var test = CreateProject("FOAM409", setting);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(
            severity is { } reported ? [("FOAM409", reported, isSuppressed)] : [],
            diagnostics.Select(static issue => (issue.Id, issue.Severity, issue.IsSuppressed)));
    }

    [Fact]
    public void Link_Should_FailTheLibrary_When_ItHidesAnUncheckedWriteFromItsCallers()
    {
        // arrange
        var library = CreateProject("FOAM401", "NoWarn");

        // act
        var built = library.Run();
        var caller = new CompilationTest(
            """
            using Foam;
            namespace Other;
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => new App.Go(Id);
            }
            """,
            "Other",
            EmitContracts());
        caller.AddReference(built.EmitReference());

        // assert
        // The unchecked write is inside of the library, so only the library can report it.
        var issue = Assert.Single(built.GeneratorDiagnostics);
        Assert.Equal(("FOAM401", DiagnosticSeverity.Error, false), (issue.Id, issue.Severity, issue.IsSuppressed));
        Assert.Empty(caller.Run().GeneratorDiagnostics);
    }

    // An analyzer reports FOAM207, and the generator reports the others.
    public static MatrixTheoryData<string, string> ErrorSettings()
        => new(
            ["FOAM207", "FOAM401", "FOAM506"],
            ["NoWarn", "warning", "globalconfig none", "globalconfig warning", "editorconfig", "pragma"]);

    public static MatrixTheoryData<string, string> ErrorAttributes()
        => new(
            ["FOAM207", "FOAM401"],
            [
                "attribute on the record",
                "attribute on Execute",
                "attribute on the assembly",
                "attribute for the type",
                "attribute for the member"
            ]);

    // A project whose only finding has the id.
    private static CompilationTest CreateProject(string id, string setting)
    {
        var step = id switch
        {
            "FOAM205" => """
                Go(int Id)
                {
                    private IStep<string> Execute() => Load(Id).Map(i => CanWrite(i)).Map(_ => "never checked");
                }
                """,
            // Foam counts the proof of the step 'Check', and C# calls the member, which checks another item.
            "FOAM206" => """
                Go(int Id)
                {
                    private static S.Check Check(Item item) => new(new Item(1));

                    private IStep<string> Execute() => from i in Load(Id) where Check(i) from r in Write(i) select r;
                }
                public static partial class S
                {
                    [Step] public sealed partial record Check([Ensures<Writable>] Item Item)
                    {
                        private static bool IsWritable([Proves<Writable>] Item item) => item.Id == 1;

                        private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Denied(Item.Id));
                    }
                }
                """,
            "FOAM209" => "Go([Requires<Writable>] Item Item) { public string Execute() => \"written\"; }",
            "FOAM301" => """
                Go([Proves<Writable>] Item Item)
                {
                    private Result<Unit> Execute()
                    {
                        Result<Unit> result = Item.Id == 1 ? Ok() : Error(new Denied(Item.Id));
                        return result;
                    }
                }
                """,
            "FOAM504" => "Go(int Id) { private IStep<string> Execute() => Using(Load(Id), i => Ok(\"never released\")); }",
            "FOAM207" => """
                Go(int Id)
                {
                    private IStep<string> Execute()
                        => Load(Id)
                            .Map(i => new StepExecutor(new StepRuntime()).ExecuteAsync(new Contracts.S.Write(i)).AsTask().Result.Value);
                }
                """,
            "FOAM401" => "Go(int Id) { private IStep<string> Execute() => Load(Id).Then(i => Write(i)); }",
            "FOAM409" => "Go([Proves<Writable>] Item Item) { private bool Execute() => Item.Id == 1; }",
            _ => """
                Go(int Id)
                {
                    private IStep<string> Execute()
                        => from i in Load(Id) where S.Skip(CanWrite(i)) from r in Write(i) select r;
                }
                public static partial class S
                {
                    [Step] public sealed partial record Skip(IStep<Unit> Next) { private IStep<Unit> Execute() => Ok(); }
                }
                """
        };
        if (setting == "attribute on Execute")
        {
            step = step.Replace("private IStep", Hide(id) + " private IStep", StringComparison.Ordinal);
        }
        var test = new CompilationTest(
            (setting == "pragma" ? $"#pragma warning disable {id}\n" : "")
                + $$"""
                using Foam;
                using Contracts;
                using static Foam.Flow;
                using static Contracts.SExtensions;
                {{(id == "FOAM206" ? "using static App.SExtensions;" : "")}}
                namespace App;
                {{(setting == "attribute on the record" ? Hide(id) : "")}}
                [Step] public sealed partial record {{step}}
                """,
            "App",
            EmitContracts());
        var target = setting switch
        {
            "attribute on the assembly" or "error and attribute on the assembly" => "",
            "attribute for the type" => ", Scope = \"type\", Target = \"~T:App.Go\"",
            "attribute for the member" =>
                ", Scope = \"member\", Target = \"~M:App.Go.Execute~Foam.IStep{System.String}\"",
            _ => null
        };
        if (target is not null)
        {
            test.Add(
                $"[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"Foam\", \"{id}\"{target})]",
                "GlobalSuppressions.cs");
        }
        var options = test.Compilation.Options;
        test.SetOptions(
            setting switch
            {
                "NoWarn" => options.WithSpecificDiagnosticOptions([new(id, ReportDiagnostic.Suppress)]),
                "warning" => options.WithSpecificDiagnosticOptions([new(id, ReportDiagnostic.Warn)]),
                "error" or "error and attribute on the assembly" =>
                    options.WithSpecificDiagnosticOptions([new(id, ReportDiagnostic.Error)]),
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
            public static partial class S
            {
                [Step] public readonly partial record struct Load(int Id) { private Item Execute() => new(Id); }
                [Step] public sealed partial record CanWrite([Ensures<Writable>] Item Item)
                {
                    private static bool IsWritable([Proves<Writable>] Item item) => item.Id == 1;

                    private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Denied(Item.Id));
                }
                [Step] public readonly partial record struct Write([Requires<Writable>] Item Item)
                {
                    private string Execute() => "written";
                }
            }
            """,
            "Contracts").Run().EmitReference();

    private static string Hide(string id) => $"[System.Diagnostics.CodeAnalysis.SuppressMessage(\"Foam\", \"{id}\")]";

    private static void AssertAuthoredError(RunResult run, string id)
    {
        var issue = Assert.Single(run.GeneratorDiagnostics, diagnostic => diagnostic.Id == id);
        Assert.Equal((DiagnosticSeverity.Error, false), (issue.Severity, issue.IsSuppressed));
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
            return tree.FilePath == file && diagnosticId == id;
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
