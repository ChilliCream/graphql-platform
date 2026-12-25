using System.Reflection;
using System.Runtime.Loader;
using CookieCrumble;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class RecoveryTests
{
    private const string Declarations = """
        using Foam;
        using static Foam.Flow;
        namespace Store;

        public record Found;
        public record Missing(int Id);
        public record Locked;
        public record Busy;

        [Step]
        public sealed partial record Lookup(int Id)
        {
            private Result<int> Execute() => Id switch
            {
                0 => Error(new Missing(Id)),
                1 => Error(new Locked()),
                _ => Ok(Id)
            };
        }

        [Step]
        public sealed partial record Create(int Id)
        {
            private Result<int> Execute() => Id == 0 ? Error(new Busy()) : Ok(Id);
        }

        [Step]
        public sealed partial record Always(int Id)
        {
            [return: Post<Found>]
            private Result<int> Execute() => Ok(Id);
        }

        [Step]
        public sealed partial record Use([Pre<Found>] int Value)
        {
            private Result<int> Execute() => Ok(Value);
        }

        [Step]
        public sealed partial record Check([Post<Found>] int Value)
        {
            private Result<Unit> Execute() => Value > 0 ? Ok() : Error(new Missing(Value));
        }
        """;

    private const string Imports = """
        using Foam;
        using Store;
        using MissingAlias = Store.Missing;
        using static Foam.Flow;
        using static Store.Steps;
        namespace App;

        """;

    private static string UnreachableFallback(string source)
        => $"'OrElse' handles the errors of a step that has none. '{source}' cannot fail. "
        + "Remove the 'OrElse' call."
        + DiagnosticMessages.Docs("FOAM309");

    private static string BroadFallback(
        string step,
        string source,
        string fallback,
        string errors,
        params string[] fixes)
        => $"Fallback '{fallback}' in 'App.{step}' handles every declared error. '{source}' can produce '{errors}'. "
        + (
            fixes.Length == 0
                ? ""
                : $"Select one intended error with a switch arm: {string.Join(" or ", fixes.Select(fix => $"'{fix}'"))}. ")
        + "Do not recover unrelated errors by default. "
        + "See https://chillicream.com/docs/foam/diagnostics/foam304 or docs/diagnostics/FOAM304.md in the Foam package.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_KeepTheSameErrors_When_RecoverySelectorsUseDifferentSyntax(bool useMetadata)
    {
        // arrange
        var (test, _) = CreateTest(
            useMetadata,
            """
            [Step] public partial record Explicit(int Id)
            {
                private IStep<int> Execute() => Lookup(Id).OrElse(failure => failure switch { MissingAlias e => Create(e.Id), _ => failure });
            }

            [Step] public partial record Typed(int Id)
            {
                private IStep<int> Execute() => Lookup(Id).OrElse(failure => failure switch { Missing e => Create(e.Id), _ => failure });
            }

            [Step] public partial record Operator(int Id)
            {
                private IStep<int> Execute() => Lookup(Id).OrElse(failure => failure switch { Missing e => Create(e.Id), _ => failure });
            }

            [Step] public partial record Query(int Id)
            {
                private IStep<int> Execute()
                    => from value in Lookup(Id).OrElse(error => error switch { global::Store.Missing e => Create(e.Id), _ => error })
                       select value;
            }

            [Step] public partial record Translation(int Id)
            {
                private IStep<int> Execute() => Lookup(Id).OrElse(failure => failure switch { Missing => (Result<int>)Error<Busy>(new Busy()), _ => failure });
            }

            [Step] public partial record Substitute(int Id)
            {
                private IStep<int> Execute() => Lookup(Id).OrElse(failure => failure switch { Missing e => Ok(e.Id + 10), _ => failure });
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        Assert.Empty(CompilerIssues(run));
        var recoveryForms = new[] { "Explicit", "Typed", "Operator", "Query", "Translation" };
        Assert.Equal(
            Enumerable.Repeat(new[] { "Busy", "Locked" }, recoveryForms.Length),
            recoveryForms.Select(name => ContractTypes(run, name, 0)));
        Assert.Equal(["Locked"], ContractTypes(run, "Substitute", 0));
    }

    [Fact]
    public async Task Generate_Should_ReportOnlyUnknownStep_When_TypedRecoveryFollowsAMisspelledFactory()
    {
        // arrange
        const string body = """
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => Store.Steps.Lokup(Id).OrElse(failure => failure switch { Missing e => Ok(e.Id), _ => failure });
            }
            """;
        var (test, _) = CreateTest(useMetadata: false, body);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();
        test.Replace("Steps.cs", Imports + body.Replace("Steps.Lokup", "Steps.Lookup", StringComparison.Ordinal));
        var repaired = test.Run();
        var repairedDiagnostics = await repaired.AnalyzeAsync();

        // assert
        Assert.Empty(repairedDiagnostics);
        Assert.Empty(CompilerIssues(repaired));
        Assert.Equal(["FOAM210"], diagnostics.Select(static issue => issue.Id));
    }

    [Fact]
    public async Task Generate_Should_ReportOnlyAmbiguousStep_When_TypedRecoveryFollowsAnAmbiguousFactory()
    {
        // arrange
        const string body = """
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => Lookup(Id).OrElse(failure => failure switch { Store.Missing e => Ok(e.Id), _ => failure });
            }
            """;
        const string otherImport = "using static Other.Steps;\n";
        var test = new CompilationTest(otherImport + Imports + body);
        test.Add(Declarations, "Store.cs");
        test.Add(
            """
            using Foam;
            namespace Other;

            [Step] public sealed partial record Lookup(int Id)
            {
                private Result<int> Execute() => Flow.Ok(Id);
            }
            """,
            "Other.cs");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();
        test.Replace(
            "Steps.cs",
            otherImport + Imports + body.Replace("Lookup(Id)", "Store.Steps.Lookup(Id)", StringComparison.Ordinal));
        var repaired = test.Run();
        var repairedDiagnostics = await repaired.AnalyzeAsync();

        // assert
        Assert.Empty(repairedDiagnostics);
        Assert.Empty(CompilerIssues(repaired));
        Assert.Equal(["FOAM202"], diagnostics.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData(".OrElse(error => error switch { Missing => Ok(10), _ => error })", false)]
    [InlineData(".OrElse(Create(Id))", true)]
    public async Task Generate_Should_RejectASecondArm_When_AnEarlierHandlerRemovesTheError(
        string earlierHandler,
        bool eager)
    {
        // arrange
        var (test, _) = CreateTest(
            useMetadata: false,
            $$"""
            [Step] public sealed partial record RecoverTwice(int Id)
            {
                private IStep<int> Execute() => Lookup(Id)
                    {{earlierHandler}}
                    .OrElse(error => error switch { Missing => Ok(20), _ => error });
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(eager ? ["FOAM304"] : Array.Empty<string>(), (await run.AnalyzeAsync()).Select(issue => issue.Id));
        var issue = Assert.Single(CompilerIssues(run), static issue => issue.Id == "CS8121");
        var span = issue.Location.GetMappedLineSpan();
        Assert.Equal("Steps.cs", span.Path);
        var text = run
            .Input.SyntaxTrees.Single(tree => tree.FilePath == span.Path)
            .GetText(TestContext.Current.CancellationToken);
        Assert.Contains(
            ".OrElse(error => error switch { Missing => Ok(20)",
            text.Lines[span.StartLinePosition.Line].ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_PreserveSourceGuarantees_When_FallbackCannotRun(bool useMetadata)
    {
        // arrange
        var (test, _) = CreateTest(
            useMetadata,
            """
            [Step] public partial record Unreachable(int Id)
            {
                private IStep<int> Execute() => Always(Id).OrElse<int>(Create(Id));
            }

            [Step] public partial record Nested(int Id)
            {
                private IStep<int> Execute() => (Always(Id).OrElse(Create(Id)).OrElse(Lookup(Id))).Then(x => Use(x));
            }

            [Step] public partial record Reachable(int Id)
            {
                private IStep<int> Execute() => Lookup(Id).OrElse(Create(Id));
            }

            [Step] public partial record Impossible(int Id)
            {
                private IStep<int> Execute() => Always(Id).OrElse(Create(Id)).OrElse(failure => failure switch { Busy => Ok(Id), _ => failure });
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(CompilerIssues(run));
        Assert.Equal(
            [
                ("FOAM309", UnreachableFallback("Always(Id)"), "Always(Id).OrElse<int>(Create(Id))"),
                ("FOAM309", UnreachableFallback("Always(Id)"), "Always(Id).OrElse(Create(Id))"),
                (
                    "FOAM309",
                    UnreachableFallback("Always(Id).OrElse(Create(Id))"),
                    "Always(Id).OrElse(Create(Id)).OrElse(Lookup(Id))"),
                (
                    "FOAM304",
                    BroadFallback(
                        "Reachable",
                        "Lookup(Id)",
                        "Create(Id)",
                        "Store.Locked, Store.Missing",
                        "Lookup(Id).OrElse(error => error switch { global::Store.Locked => Create(Id), _ => error })",
                        "Lookup(Id).OrElse(error => error switch { global::Store.Missing => Create(Id), _ => error })"),
                    "Lookup(Id).OrElse(Create(Id))"),
                ("FOAM309", UnreachableFallback("Always(Id)"), "Always(Id).OrElse(Create(Id))"),
                (
                    "FOAM309",
                    "'OrElse' handles the errors of a step that has none. 'Always(Id).OrElse(Create(Id))' cannot fail. "
                        + "Remove the 'OrElse' call."
                        + DiagnosticMessages.Docs("FOAM309"),
                    "Always(Id).OrElse(Create(Id)).OrElse(failure => failure switch { Busy => Ok(Id), _ => failure })")
            ],
            DescribeIssues(run, diagnostics));
        Assert.Equal(
            [Array.Empty<string>(), new[] { "Found" }, Array.Empty<string>(), new[] { "Busy" }],
            new[]
            {
                ContractTypes(run, "Unreachable", 0),
                ContractTypes(run, "Unreachable", 1),
                ContractTypes(run, "Nested", 0),
                ContractTypes(run, "Reachable", 0)
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RejectAPrecondition_When_OnlyTheFailedSourceCheckedTheValue(bool useMetadata)
    {
        // arrange
        var (test, _) = CreateTest(
            useMetadata,
            """
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => Check(Id).Then(_ => Lookup(Id))
                    .OrElse(failure => failure switch { Locked => Use(Id), _ => failure });
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(CompilerIssues(run));
        Assert.Equal(
            [
                (
                    "FOAM401",
                    DiagnosticMessages.MissingCondition("Use(Id)", "Found", useMetadata ? "value" : "Value", "Id"),
                    "Id")
            ],
            DescribeIssues(run, diagnostics));
    }

    [Fact]
    public async Task Generate_Should_KeepTheReachableChildContract_When_FallbackNeedsScope()
    {
        // arrange
        var (test, _) = CreateTest(
            useMetadata: false,
            """
            public record Connection;

            [Step] public partial record Read
            {
                private Result<int> Execute([Scoped] Connection connection) => Ok(1);
            }

            [Step] public partial record NoResource
            {
                private IStep<int> Execute() => Always(1).OrElse(new Read());
            }

            [Step] public partial record WithConnection(IStep<int> Next)
            {
                private IStep<int> Execute() => Always(1).OrElse(Next).Then(_ => Provide(Next, new Connection()));
            }

            [Step] public partial record Open(IStep<int> Next)
            {
                private IStep<int> Execute() => Next.OrElse(failure => failure switch { Missing e => Ok(e.Id), _ => failure });
            }

            [Step] public partial record OpaqueFallback
            {
                private IStep<int> Execute() => Always(1).OrElse(Hidden());

                private static IStep<int> Hidden() => Ok(1);
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(CompilerIssues(run));
        Assert.Equal(
            [
                ("FOAM309", UnreachableFallback("Always(1)"), "Always(1).OrElse(new Read())"),
                ("FOAM309", UnreachableFallback("Always(1)"), "Always(1).OrElse(Next)"),
                (
                    "FOAM506",
                    "Wrapper 'Open' does not run child 'Next' exactly once on every successful path. "
                        + "Run the original child 'Next' once on each successful path. Do not replace the child with a synthetic Ok."
                        + " See https://chillicream.com/docs/foam/diagnostics/foam506 or docs/diagnostics/FOAM506.md in the Foam package.",
                    "Open"),
                (
                    "FOAM507",
                    "Recovery 'OrElse' in 'Open' handles errors from child 'Next'. The child's error set is open inside the wrapper. "
                        + "Handle the error after calling 'Open', where the child's errors are known."
                        + " See https://chillicream.com/docs/foam/diagnostics/foam507 or docs/diagnostics/FOAM507.md in the Foam package.",
                    "Next.OrElse(failure => failure switch { Missing e => Ok(e.Id), _ => failure })"),
                ("FOAM309", UnreachableFallback("Always(1)"), "Always(1).OrElse(Hidden())"),
                (
                    "FOAM201",
                    "'App.OpaqueFallback' cannot compose 'Hidden()'. 'InvocationExpression' has no plan node for this use. "
                        + "Move the work into a leaf returning a value or a 'Result<T>'. Compose that leaf at this site. Do not cast the expression to 'IStep<T>' to hide its shape. "
                        + DiagnosticTail("FOAM201"),
                    "Hidden()"),
                (
                    "FOAM206",
                    "'Hidden()' in 'global::App.OpaqueFallback' binds to the wrong operation. "
                        + "C# selects 'App.OpaqueFallback.Hidden()', not 'Foam operation Hidden'. Qualify the intended target. "
                        + DiagnosticTail("FOAM206"),
                    "Hidden"),
                (
                    "FOAM212",
                    "'App.OpaqueFallback' composes the result of helper 'Hidden'. "
                        + "Compose the helper's steps directly at this call site. "
                        + "Do not replace the helper with another method that returns a step. "
                        + DiagnosticTail("FOAM212"),
                    "Hidden()")
            ],
            DescribeIssues(run, diagnostics));
        Assert.Equal(
            [Array.Empty<string>(), new[] { "Connection" }],
            new[] { ContractTypes(run, "NoResource", 2), ContractTypes(run, "WithConnection", 3) });
    }

    [Fact]
    public async Task Generate_Should_RefreshFallbackReachability_When_TheSourceChanges()
    {
        // arrange
        const string body = """
            [Step] public partial record Choose(int Id)
            {
                private IStep<int> Execute() => Lookup(Id).OrElse(Create(Id));
            }
            """;
        var (test, producer) = CreateTest(useMetadata: true, body);
        var before = test.Run();
        test.Replace("Steps.cs", Imports + body.Replace("Lookup(Id)", "Always(Id)", StringComparison.Ordinal));

        // act
        var warm = test.Run();
        var clean = test.RunFresh();
        var diagnostics = await warm.AnalyzeAsync();

        // assert
        Assert.Equal(["Busy"], ContractTypes(before, "Choose", 0));
        Assert.Equal(["Found"], ContractTypes(warm, "Choose", 1));
        Assert.Equal(clean.GetSource("Foam.Root.App.Choose"), warm.GetSource("Foam.Root.App.Choose"));
        Assert.Equal(
            [("FOAM309", UnreachableFallback("Always(Id)"), "Always(Id).OrElse(Create(Id))")],
            DescribeIssues(warm, diagnostics));
        Assert.Empty(CompilerIssues(warm));
        await warm.GetSnapshot(previous: before, reference: producer, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static (CompilationTest Test, RunResult? Producer) CreateTest(bool useMetadata, string body)
    {
        if (useMetadata)
        {
            var producer = new CompilationTest(Declarations, "Store").Run();
            return (
                new CompilationTest(Imports + body, reference: producer.EmitReference(metadataOnly: true)),
                producer);
        }

        var test = new CompilationTest(Imports + body);
        test.Add(Declarations, "Store.cs");
        return (test, null);
    }

    private static string[] ContractTypes(RunResult run, string name, int index)
    {
        var contract = run
            .Output.GetTypeByMetadataName($"App.{name}")!
            .GetAttributes()
            .Single(attribute => attribute.AttributeClass?.Name == nameof(StepContractAttribute));
        return index < contract.ConstructorArguments.Length
            ? contract.ConstructorArguments[index].Values.Select(value => ((ITypeSymbol)value.Value!).Name).ToArray()
            : [];
    }

    private static IEnumerable<Diagnostic> CompilerIssues(RunResult run)
        => run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);

    private static Assembly LoadAssembly(AssemblyLoadContext context, RunResult run)
    {
        using var stream = new MemoryStream();
        var emission = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(emission.Diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }

    private static ValueTask<Result<int>> RunStepAsync(Type type)
        => TestExecutor.ExecuteAsync(
            (IStep<int>)Activator.CreateInstance(type)!,
            cancellationToken: TestContext.Current.CancellationToken);

    private static string DiagnosticTail(string id)
        => $"See https://chillicream.com/docs/foam/diagnostics/{id.ToLowerInvariant()} or docs/diagnostics/{id}.md in the Foam package.";

    private static (string Id, string Source)[] ErrorTypeSites(RunResult run, IEnumerable<Diagnostic> diagnostics)
    {
        var issues = DescribeIssues(run, diagnostics).ToArray();
        Assert.All(
            issues,
            static issue =>
            {
                Assert.Contains(
                    "has no verified error type. The error type is '",
                    issue.Message,
                    StringComparison.Ordinal);
                Assert.EndsWith(DiagnosticTail("FOAM302"), issue.Message, StringComparison.Ordinal);
            });
        return issues.Select(static issue => (issue.Id, issue.Source)).ToArray();
    }

    private static IEnumerable<(string Id, string Message, string Source)> DescribeIssues(
        RunResult run,
        IEnumerable<Diagnostic> diagnostics)
    {
        foreach (var issue in diagnostics)
        {
            var path = issue.Location.GetLineSpan().Path;
            var tree = run.Input.SyntaxTrees.Single(tree => tree.FilePath == path);
            yield return (
                issue.Id,
                DiagnosticMessages.ConditionSubject(issue),
                tree.GetText().ToString(issue.Location.SourceSpan));
        }
    }
}
