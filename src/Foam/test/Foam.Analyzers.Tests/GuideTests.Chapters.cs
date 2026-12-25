using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    [Fact]
    public async Task Readme_Should_RunTheCheckedRename_When_UsingTheProjectsModel()
    {
        // arrange
        var chapter = Read("README");
        var files = ExampleFiles("Projects");
        files["RenameProject.cs"] = Assert.Single(ChapterBlock().Matches(chapter)).Groups["code"].Value;
        var expected = Assert.Single(OutputBlock().Matches(chapter)).Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(files);

        // assert
        Assert.Equal(expected, output);
    }

    [Theory]
    [InlineData("Run a step for each item with ForEach", 1)]
    [InlineData("Overlap independent steps with WhenAll", 1)]
    [InlineData("Overlap item steps with ParallelForEach", 2)]
    [InlineData("Collect every failure with Validate", 2)]
    public async Task Composition_Should_PrintTheDocumentedOutput_When_RunningAGroupOfSteps(string heading, int blocks)
    {
        // arrange
        var section = CompositionSection(heading);
        var examples = ChapterBlock().Matches(section);
        Assert.Equal(blocks, examples.Count);
        var expected = Assert.Single(OutputBlock().Matches(section)).Groups["text"].Value;
        var files = new Dictionary<string, string> { ["Program.cs"] = examples[0].Groups["code"].Value };

        // act
        var output = await CompileAndRunAsync(files);

        // assert
        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task Composition_Should_PrintTheSameOutput_When_TheLoopGetsTheDocumentedLimit()
    {
        // arrange
        var section = CompositionSection("Overlap item steps with ParallelForEach");
        var examples = ChapterBlock().Matches(section);
        var limited = examples[1].Groups["code"].Value;
        var program = examples[0]
            .Groups["code"]
            .Value.Replace(
                "ParallelForEach(Order.Lines, line => GetPrice(line.Sku))",
                limited,
                StringComparison.Ordinal);
        Assert.Contains(limited, program, StringComparison.Ordinal);
        var files = new Dictionary<string, string>
        {
            ["Program.cs"] = program,
            ["PriceApi.cs"] = "public static class PriceApi { public const int MaxConnections = 2; }"
        };

        // act
        var output = await CompileAndRunAsync(files);

        // assert
        Assert.Equal(Assert.Single(OutputBlock().Matches(section)).Groups["text"].Value, output);
    }

    [Fact]
    public async Task Composition_Should_KeepTheGroupAsOneEntry_When_TheInnerStepReplacesItsFailure()
    {
        // arrange
        var examples = ChapterBlock().Matches(CompositionSection("Collect every failure with Validate"));
        var group = examples[1].Groups["code"].Value;
        var program = examples[0]
            .Groups["code"]
            .Value.Replace(
                "var executor = new StepExecutor();\n",
                """
                var executor = new StepExecutor();

                Console.WriteLine(await executor.ExecuteAsync(ChangePassword("1", "2")) switch
                {
                    int => "changed",
                    ValidationFailed failed => string.Join(", ", failed.Errors.Select(error => error.GetType().Name))
                });

                """,
                StringComparison.Ordinal);
        var files = new Dictionary<string, string>
        {
            ["Program.cs"] = program,
            ["ChangePassword.cs"] = $$"""
                using System.Collections.Immutable;
                using Foam;
                using static Foam.Flow;
                using static Steps;

                public sealed record PasswordsRejected(ImmutableArray<object> Errors);

                [Step]
                public sealed partial record ChangePassword(string Password, string Confirmation)
                {
                    private IStep<int> Execute()
                        => Validate(ParseEmail("ada"), {{group}}).Map((_, _) => 1);
                }
                """
        };

        // act
        var output = await CompileAndRunAsync(files);

        // assert
        Assert.StartsWith("InvalidEmail, PasswordsRejected\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_Should_PrintTheDocumentedResult_When_TheThirdAttemptSucceeds()
    {
        // arrange
        var chapter = Read("fibers");
        var example = Assert.Single(ChapterBlock().Matches(chapter)).Groups["code"].Value;
        var files = new Dictionary<string, string> { ["Program.cs"] = example };
        var expected = Assert.Single(OutputBlock().Matches(chapter)).Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(files, withResilience: true);

        // assert
        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task ObservingSteps_Should_PrintTheDocumentedOutput_When_AListenerObservesThePayment()
    {
        // arrange
        var chapter = Read("observing-steps");
        var files = CodeBlock().Matches(chapter).ToDictionary(m => m.Groups["file"].Value, m => m.Groups["code"].Value);
        var withoutContainer = new Dictionary<string, string>(files)
        {
            ["Program.cs"] = Snippet(chapter, "using Foam;")
        };
        var traced = new Dictionary<string, string>(files)
        {
            ["Program.cs"] = Snippet(chapter, "using System.Diagnostics;")
        };
        var expected = OutputBlock().Matches(chapter).Select(m => m.Groups["text"].Value);

        // act
        string[] outputs =
        [
            await CompileAndRunAsync(files),
            await CompileAndRunAsync(withoutContainer),
            await CompileAndRunAsync(traced)
        ];

        // assert
        Assert.Equal(files.Count + 2, ChapterBlock().Matches(chapter).Count);
        Assert.Equal(expected, outputs);
    }

    [Fact]
    public async Task Testing_Should_PrintTheDocumentedOutput_When_AStepIsReplaced()
    {
        // arrange
        var chapter = Read("testing");
        var files = CodeBlock().Matches(chapter).ToDictionary(m => m.Groups["file"].Value, m => m.Groups["code"].Value);
        files["Program.cs"] += $"\n{Snippet(chapter, "var slow")}\n{Snippet(chapter, "var entered")}";
        // The documented short form in a namespace below that of the steps.
        files["ShortNames.cs"] = """
            using Foam;
            using static Projects.Steps;

            namespace Projects.Tests;

            public static class ShortNames
            {
                public static StepReplacement Denied { get; } = CanWrite.Replace((step, _) => new(new AccessDenied(step.Project.Id)));

                public static IStep<Project> Work => GetProjectById(1);
            }
            """;
        var oneCall = new Dictionary<string, string>(files)
        {
            ["Program.cs"] = Snippet(chapter, "using Foam;", contains: "In<CompareProjects>")
        };
        // The expectation of the guide runs with the program that it belongs to.
        var logged = new Dictionary<string, string>(files)
        {
            ["Program.cs"] = $"{Snippet(chapter, "using Foam;", contains: "CallLog")}\n{Snippet(chapter, "Assert.")}",
            ["Assert.cs"] = """
                using System.Linq;

                public static class Assert
                {
                    public static void Equal(IEnumerable<Foam.IStep> expected, IEnumerable<Foam.IStep> actual)
                    {
                        if (!expected.SequenceEqual(actual))
                        {
                            throw new InvalidOperationException(string.Join(", ", actual));
                        }
                    }
                }
                """
        };
        var expected = OutputBlock().Matches(chapter).Select(m => m.Groups["text"].Value);

        // act
        string[] outputs =
        [
            await CompileAndRunAsync(files),
            await CompileAndRunAsync(oneCall),
            await CompileAndRunAsync(logged, withTesting: true)
        ];

        // assert: the two files, three snippets and two further programs of the guide.
        Assert.Equal(7, ChapterBlock().Matches(chapter).Count);
        Assert.Equal(expected, outputs);
    }

    [Theory]
    [InlineData("Projects", "README")]
    [InlineData("Transactions", "resources")]
    public async Task Example_Should_PrintTheDocumentedOutput_When_Executed(string project, string chapter)
    {
        // arrange
        var files = ExampleFiles(project);
        var expected = Assert.Single(OutputBlock().Matches(Read(chapter))).Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(files, withResilience: project == "Transactions");

        // assert
        Assert.Equal(expected, output);
    }

    [Fact]
    public void Resources_Should_UseTheRunnableDeclarations_When_ExplainingTheTransaction()
    {
        // arrange
        var examples = ExampleFiles("Transactions");
        var chapter = Read("resources");

        // act
        var wrapper = Snippet(chapter, "[Step]", "record Transaction<T>");
        var lookup = Snippet(chapter, "[Step]", "record struct GetProjectById");
        var operation = Snippet(chapter, "[Step]", "record EnsureProject");

        // assert
        Assert.Contains(wrapper, examples["Transaction.cs"], StringComparison.Ordinal);
        Assert.Contains(lookup, examples["GetProjectById.cs"], StringComparison.Ordinal);
        Assert.Contains(operation, examples["EnsureProject.cs"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resources_Should_CompileWithoutADiagnostic_When_EachItemSuppliesItsOwnResource()
    {
        // arrange
        var test = new CompilationTest(ImplicitUsings);
        test.Add(Snippet(Read("resources"), "using System;", "record GetPrices"), "Prices.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Fact]
    public async Task Resources_Should_RetryWithinTheBudget_When_UsingTheDocumentedSchedule()
    {
        // arrange
        // A composition is one expression, so the documented schedule goes where the snippet names it.
        var lines = Snippet(Read("resources"), "var schedule = Exponential").Split('\n');
        var schedule = lines[0].Replace("var schedule = ", "", StringComparison.Ordinal).TrimEnd(';');
        var acquire = lines[1]
            .Replace("var acquire = ", "", StringComparison.Ordinal)
            .Replace("(schedule)", $"({schedule})", StringComparison.Ordinal)
            .TrimEnd(';');
        var files = new Dictionary<string, string>
        {
            ["Program.cs"] = $$"""
                using Foam;
                using Foam.Resilience;
                using static Foam.Flow;
                using static Foam.Resilience.Schedule;
                using static Steps;

                var result = await new StepExecutor().ExecuteAsync(new Open());
                Console.WriteLine($"{result.Value}");

                public sealed record StoreBusy;
                [Step] public partial record Begin
                {
                    private int _calls;
                    private Result<int> Execute() => ++_calls == 1 ? Error(new StoreBusy()) : Ok(_calls);
                }
                [Step] public partial record Open
                {
                    private IStep<int> Execute() => {{acquire}};
                }
                """
        };

        // act
        var output = await CompileAndRunAsync(files, withResilience: true);

        // assert
        Assert.Equal("2\n", output);
    }

    [Fact]
    public async Task Retry_Should_FollowTheError_When_TheLimitIsTransient()
    {
        // arrange
        var retry = Snippet(Read("resources"), "ChargeCard(Card).Retry(");
        var files = new Dictionary<string, string>
        {
            ["Program.cs"] = $$"""
                using Foam;
                using Foam.Resilience;
                using static Foam.Flow;
                using static Foam.Resilience.Schedule;
                using static Steps;

                var executor = new StepExecutor();
                foreach (var card in new[] { new Card(isTransient: true), new Card(isTransient: false) })
                {
                    await executor.ExecuteAsync(new Pay(card));
                    Console.WriteLine($"{card.Calls}");
                }

                public sealed class Card(bool isTransient)
                {
                    public bool IsTransient => isTransient;
                    public int Calls { get; set; }
                }
                public sealed record RateLimited(bool IsTransient, TimeSpan? RetryAfter);
                [Step] public partial record ChargeCard(Card Card)
                {
                    private Result<int> Execute() => ++Card.Calls < 3 || !Card.IsTransient
                        ? Error(new RateLimited(Card.IsTransient, TimeSpan.Zero))
                        : Ok(Card.Calls);
                }
                [Step] public partial record Pay(Card Card)
                {
                    private IStep<int> Execute() => {{retry}};
                }
                """
        };

        // act
        var output = await CompileAndRunAsync(files, withResilience: true);

        // assert
        Assert.Equal("3\n1\n", output);
    }

    [Fact]
    public async Task CountCalls_Should_CountTheRightInvocations_When_PlacedInsideOrOutsideRetry()
    {
        // arrange
        var chapter = Read("wrapping-steps");
        var calls = Snippet(chapter, "using Foam;", "CountCalls<T>");
        var core = new CompilationTest(ImplicitUsings);
        core.Add(calls, "CountCalls.cs");
        var examples = Snippet(chapter, "// Count the two")
            .Split('\n')
            .Where(line => line.StartsWith("Begin()", StringComparison.Ordinal))
            .ToArray();
        var files = new Dictionary<string, string>
        {
            ["CountCalls.cs"] = calls,
            ["Program.cs"] = $$"""
                using Foam;
                using Foam.Resilience;
                using Observability;
                using static Foam.Flow;
                using static Foam.Resilience.Schedule;
                using static Observability.Steps;
                using static Steps;

                var executor = new StepExecutor();
                var first = new Counter();
                var second = new Counter();
                await executor.ExecuteAsync(new Attempts(first));
                await executor.ExecuteAsync(new Operations(second));
                Console.WriteLine($"{first.Calls} {second.Calls}");

                var missing = new Counter();
                await executor.ExecuteAsync(new MeasureMissing(0, missing));
                Console.WriteLine($"{missing.Calls}");

                public sealed record StoreBusy;
                public sealed record Project(int Id, string Name, bool Writable);
                public sealed record ProjectNotFound(int Id);
                [Step] public partial record Begin
                {
                    private int _calls;
                    private Result<int> Execute() => ++_calls == 1 ? Error(new StoreBusy()) : Ok(_calls);
                }
                [Step] public partial record GetProjectById(int Id)
                {
                    private Result<Project> Execute() => Id == 0
                        ? Error(new ProjectNotFound(Id))
                        : Ok(new Project(Id, "Draft", true));
                }
                [Step] public partial record Attempts(Counter Counter)
                {
                    private IStep<int> Execute() => {{examples[0]}};
                }
                [Step] public partial record Operations(Counter Counter)
                {
                    private IStep<int> Execute() => {{examples[1]}};
                }
                [Step] public partial record MeasureMissing(int Id, Counter Counter)
                {
                    private IStep<Project> Execute() => {{Snippet(chapter, "GetProjectById(Id).OrElse(")}};
                }
                """
        };

        // act
        var wrappers = core.Run();
        var output = await CompileAndRunAsync(files, withResilience: true);

        // assert
        wrappers.AssertValid();
        Assert.Empty(await wrappers.AnalyzeAsync());
        Assert.Equal("2 1\n1\n", output);
    }

    [Fact]
    public async Task OrElse_Should_WaitAndRetryOnce_When_TheFirstLoadIsBusy()
    {
        // arrange
        var body = Snippet(Read("wrapping-steps"), "Load(Id).OrElse(");
        var files = new Dictionary<string, string>
        {
            ["Program.cs"] = $$"""
                using Foam;
                using static Foam.Flow;
                using static Steps;

                var executor = new StepExecutor();
                foreach (var id in new[] { 1, 2, 3 })
                {
                    await executor.ExecuteAsync(new Read(id, TimeSpan.Zero));
                }

                public record Busy;
                public record Missing;
                [Step] public partial record Load(int Id)
                {
                    private Result<int> Execute()
                    {
                        Console.WriteLine(Id.ToString());
                        return Id switch
                        {
                            1 => Ok(Id),
                            2 => Error(new Busy()),
                            _ => Error(new Missing())
                        };
                    }
                }

                [Step] public partial record Wait(TimeSpan Delay)
                {
                    private async ValueTask<Result<Unit>> Execute(CancellationToken cancellationToken)
                    {
                        Console.WriteLine("wait");
                        await Task.Delay(Delay, cancellationToken);
                        return Ok();
                    }
                }

                [Step] public partial record Read(int Id, TimeSpan Delay)
                {
                    private IStep<int> Execute() => {{body}};
                }
                """
        };

        // act
        var output = await CompileAndRunAsync(files);

        // assert
        Assert.Equal("1\n2\nwait\n2\n3\n", output);
    }

    [Fact]
    public async Task Conditions_Should_IdentifyOnlyTheUnsafeWrites_When_CompilingTheChapter()
    {
        // arrange
        var chapter = Read("conditions");
        var test = new CompilationTest(ImplicitUsings);
        var checks = Snippet(chapter, "public sealed class Writable");
        var example = ExampleFiles("Projects");
        string[] sources =
        [
            "Project.cs",
            "ProjectStore.cs",
            "AccessDenied.cs",
            "ProjectNotFound.cs",
            "GetProjectById.cs"
        ];
        foreach (var file in sources)
        {
            test.Add(example[file], file);
        }
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Projects;
            {{checks}}
            """,
            "Checks.cs");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Projects.Steps;
            namespace Projects;
            public sealed record EditRejected(int Id);
            {{Snippet(chapter, "[Step]", "record RenameProject")}}
            {{Snippet(chapter, "public interface IProjectArchive")}}
            [Step] public sealed partial record WrongProject(int Id, string Name)
            {
                private IStep<Project> Execute() =>
                    {{Snippet(chapter, "// Fails")}}
            }
            [Step] public sealed partial record NamedReplacement(Project Project, string Name)
            {
                private IStep<Project> Execute() =>
                    {{Snippet(chapter, "// The replacement")}}
            }
            """,
            "Conditions.cs");
        foreach (var (name, clause) in new[] { ("Translate", ".MapError("), ("Ignore", ".OrElse(") })
        {
            var where = Snippet(chapter, "where", clause);
            test.Add(
                $$"""
                using Foam;
                using static Foam.Flow;
                using static Projects.Steps;
                namespace Projects;
                [Step] public sealed partial record {{name}}(int Id, string Name)
                {
                    private IStep<Project> Execute()
                        => from project in GetProjectById(Id)
                           {{where}}
                           from updated in Rename(project, Name)
                           select updated;
                }
                """,
                name + ".cs");
        }

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        Assert.All(issues, d => Assert.Equal("FOAM401", d.Id));
        Assert.Equal(["Conditions.cs", "Ignore.cs"], issues.Select(d => d.Location.GetLineSpan().Path).Order());
    }

    [Fact]
    public async Task Dispatch_Should_CompileCallerAndLeafExamples_When_UsingTheExampleModel()
    {
        // arrange
        var chapter = Read("dispatch");
        var test = new CompilationTest(ImplicitUsings, outputKind: OutputKind.ConsoleApplication);
        AddDependencyInjection(test);
        foreach (var (path, code) in ExampleFiles("Projects"))
        {
            if (path != "Program.cs")
            {
                test.Add(code, path);
            }
        }
        Assert.Equal(12, ChapterBlock().Matches(chapter).Count);
        test.Add(
            $$"""
            using Foam;
            using Microsoft.Extensions.DependencyInjection;
            using Projects;
            using static Projects.Steps;
            var services = new ServiceCollection();
            {{Snippet(chapter, "services.AddFoam();")}}
            {{Snippet(chapter, "var store")}}
            {{Snippet(chapter, "if (write.TryGetValue")}}
            {{Snippet(chapter, "var lookup = GetProjectById(1);")}}
            {{Snippet(chapter, "IStep<Project> work")}}
            {{Snippet(chapter, "var root =")}}
            """,
            "Dispatch.cs");
        test.Add(
            $$"""
            using Foam;
            using static Projects.Steps;
            namespace Projects;
            {{Snippet(chapter, "public sealed class ProjectService")}}
            """,
            "ProjectService.cs");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Projects.Steps;
            namespace Projects;
            {{Snippet(chapter, "public sealed record Assigned")}}
            public interface ICatalog { ValueTask<Result<Project>> FetchAsync(int id, CancellationToken ct); }
            {{Snippet(chapter, "[Step]", "FetchProject")}}
            """,
            "Leaves.cs");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using Projects;
            namespace AsyncLookup;
            public interface IProjects { ValueTask<Project?> FindAsync(int id, CancellationToken ct); }
            {{Snippet(chapter, "[Step]", "GetProjectById")}}
            """,
            "Async.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Dispatch_Should_BindTheGeneratedValidateOnStart_When_CompilingTheStartupExamples()
    {
        // arrange
        var chapter = Read("dispatch");
        var test = new CompilationTest(ImplicitUsings, withImplementationOutput: true);
        AddDependencyInjection(test);
        test.AddReference(
            MetadataReference.CreateFromFile(
                typeof(Microsoft.Extensions.Hosting.IHostApplicationBuilder).Assembly.Location));
        foreach (var (path, code) in ExampleFiles("Projects"))
        {
            if (path != "Program.cs")
            {
                test.Add(code, path);
            }
        }
        test.Add(
            $$"""
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;

            public static class Startup
            {
                public static void Always(IServiceCollection services)
                {
                    {{Snippet(chapter, "services.AddFoam().ValidateOnStart();")}}
                }

                public static void InDevelopment(IHostApplicationBuilder builder)
                {
                    {{Snippet(chapter, "var foam =")}}
                }
            }
            """,
            "Startup.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var tree = run.Output.SyntaxTrees.Single(t => t.FilePath == "Startup.cs");
        var model = run.Output.GetSemanticModel(tree);
        var calls = (await tree.GetRootAsync(TestContext.Current.CancellationToken))
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(n => n.Expression.ToString().EndsWith("ValidateOnStart", StringComparison.Ordinal))
            .Select(n => model.GetSymbolInfo(n, TestContext.Current.CancellationToken).Symbol?.ContainingType.Name);
        // The library's own method also compiles, but it has no steps to check and fails the start.
        Assert.Equal(["FoamApplicationExtensions", "FoamApplicationExtensions"], calls);
    }

    [Theory]
    [InlineData("FOAM226")]
    [InlineData("FOAM227")]
    [InlineData("FOAM312")]
    [InlineData("FOAM313")]
    [InlineData("FOAM512")]
    public async Task DiagnosticPage_Should_ReportOnlyItsCode_When_CompilingTheExamples(string id)
    {
        // arrange
        var page = ReadDiagnosticPage(id);
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var quoted = OutputBlock().Matches(page).Select(m => m.Groups["text"].Value.TrimEnd()).ToArray();

        // act
        var issue = Assert.Single(await new CompilationTest(examples[0], withResilience: true).Run().AnalyzeAsync());

        // assert
        Assert.Equal(id, issue.Id);
        Assert.Contains(issue.GetMessage(), quoted);
        foreach (var repaired in examples[1..])
        {
            var run = new CompilationTest(repaired, withResilience: true).Run();
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
        }
    }

    [Fact]
    public async Task DiagnosticPage_Should_ReportOnlyTheMissingScope_When_CompilingEachExampleWithTheDeclarations()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM501");
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var quoted = Assert.Single(OutputBlock().Matches(page)).Groups["text"].Value.TrimEnd();
        var messages = new List<string>();
        var reported = new List<int>();

        // act
        foreach (var (index, example) in examples.Index().Skip(1))
        {
            var test = new CompilationTest(examples[0]);
            test.Add(example, "Example.cs");
            var run = test.Run();
            var issues = await run.AnalyzeAsync();
            if (issues.Length == 0)
            {
                run.AssertValid();
                continue;
            }

            var issue = Assert.Single(issues);
            Assert.Equal("FOAM501", issue.Id);
            messages.Add(issue.GetMessage());
            reported.Add(index);
        }

        // assert
        Assert.Equal([1, 4, 6, 8], reported);
        Assert.Equal(quoted, messages[0]);
    }

    [Fact]
    public async Task RequireAScope_Should_CompileWithoutADiagnostic_When_UsingTheGuideExample()
    {
        // arrange
        var example = Snippet(Read("wrapping-steps"), "using System;", "record struct SaveOrder");

        // act
        var run = new CompilationTest(example).Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("=> Transaction(SaveBoth(First, Second))", "=> SaveBoth(First, Second)", 1)]
    [InlineData("[Step, Pre<TransactionScope>]\npublic sealed", "[Step]\npublic sealed", 2)]
    public async Task RequireAScope_Should_ReportEachCall_When_TheScopeOrTheDeclarationIsMissing(
        string text,
        string replacement,
        int calls)
    {
        // arrange
        var example = Snippet(Read("wrapping-steps"), "using System;", "record struct SaveOrder");
        Assert.Contains(text, example, StringComparison.Ordinal);

        // act
        var run = new CompilationTest(example.Replace(text, replacement, StringComparison.Ordinal)).Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(Enumerable.Repeat("FOAM501", calls), issues.Select(issue => issue.Id));
    }

    private static Dictionary<string, string> ExampleFiles(string name)
        => Directory
            .EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "examples", name), "*.cs")
            .ToDictionary(p => Path.GetFileName(p), p => File.ReadAllText(p).ReplaceLineEndings("\n"));

    private static string CompositionSection(string heading)
        => Assert.Single(
            Read("composition").Split("\n## ", StringSplitOptions.None),
            text => text.StartsWith(heading + "\n", StringComparison.Ordinal));

    private static string Snippet(string chapter, string prefix, string contains = "")
        => ChapterBlock()
            .Matches(chapter)
            .Select(m => m.Groups["code"].Value)
            .Single(code =>
                code.StartsWith(prefix, StringComparison.Ordinal) && code.Contains(contains, StringComparison.Ordinal)
            );

    [GeneratedRegex(@"^```csharp\n(?<code>.*?)\n^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex ChapterBlock();

    [GeneratedRegex(@"^```text\n(?<text>.*?)^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex OutputBlock();
}
