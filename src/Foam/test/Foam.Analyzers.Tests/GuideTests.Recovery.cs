using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    [Fact]
    public async Task OrElse_Should_ReportTheMissingCase_When_TheClosedSwitchOmitsAnError()
    {
        const string page = "errors/handling-errors";
        var run = CreateGuideProject(page)
            .AddComposition("Incomplete(int Id)", "Project", Example(page, "", "// FOAM310"))
            .Compile()
            .Run();
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM310", error.Id);
        Assert.Equal("Incomplete.0.cs", error.Location.GetMappedLineSpan().Path);
        Assert.Contains("AccessDenied", error.GetMessage(), StringComparison.Ordinal);
        var diagnostics = await run
            .Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning && !d.IsSuppressed);
    }

    [Theory]
    [InlineData("FOAM302", "public sealed partial record TranslateProjectError", 0, "FOAM302")]
    [InlineData("FOAM302", "public sealed partial record TranslateProjectError", 1, null)]
    [InlineData("FOAM302", "private static ProjectNotFound Translate", 0, "FOAM302")]
    [InlineData("FOAM302", "private static ProjectNotFound Translate", 1, null)]
    [InlineData("FOAM402", "public sealed partial record GetQuantityOrFallback", 0, "FOAM402")]
    [InlineData("FOAM402", "public sealed partial record GetQuantityOrFallback", 1, null)]
    [InlineData("FOAM402", "public sealed partial record RequirePositive", 0, "FOAM402")]
    [InlineData("FOAM402", "public sealed partial record RequirePositive", 1, null)]
    [InlineData("FOAM507", "=> Child.MapError", 0, "FOAM507")]
    [InlineData("FOAM507", "=> Child.MapError", 1, null)]
    [InlineData("FOAM507", "=> Child.OrElse", 0, "FOAM506,FOAM507")]
    [InlineData("FOAM507", "=> Child.OrElse", 1, null)]
    [InlineData("FOAM507", "public sealed partial record ReadWrapped", 0, null)]
    [InlineData("FOAM507", "public sealed partial record ReadWrapped", 1, null)]
    [InlineData("FOAM507", "=> Validate(Child", 0, "FOAM507")]
    [InlineData("FOAM507", "public sealed partial record ReadBoth", 0, null)]
    [InlineData("FOAM506", "public sealed partial record OrNull", 0, "FOAM506")]
    [InlineData("FOAM506", "public sealed partial record OrNull", 1, null)]
    [InlineData("FOAM505", "Ok<T?>(default)", 0, "FOAM505")]
    [InlineData("FOAM505", "Ok<T?>(null)", 0, null)]
    [InlineData("FOAM309", "public sealed partial record FindTitle", 0, "FOAM309")]
    [InlineData("FOAM309", "public sealed partial record FindTitle", 1, null)]
    public async Task DiagnosticPage_Should_CompileTheRecoveryExamples_When_UsingTheDocumentedSteps(
        string page,
        string marker,
        int index,
        string? expected)
    {
        var chapter = ReadDiagnosticPage(page);
        var code = ChapterBlock()
            .Matches(chapter)
            .Select(m => m.Groups["code"].Value)
            .Where(s => s.Contains(marker, StringComparison.Ordinal))
            .Where(s =>
                marker != "public sealed partial record TranslateProjectError"
                || !s.Contains("private static", StringComparison.Ordinal)
            )
            .ElementAt(index);
        var test = new CompilationTest(ImplicitUsings, withResilience: true);
        test.Add(code, "Example.cs");
        if (page == "FOAM402")
        {
            test.Add(Snippet(chapter, "using Foam;", "public sealed partial record CheckQuantity"), "CheckQuantity.cs");
        }

        await AssertRecoveryDiagnostics(test, expected);
    }

    [Theory]
    [InlineData(0, "FOAM310")]
    [InlineData(1, null)]
    [InlineData(2, "FOAM310")]
    [InlineData(3, null)]
    public async Task OpenErrorSwitch_Should_RequireACatchAll_When_CompilingTheDiagnosticPage(
        int index,
        string? expected)
    {
        var snippet = ChapterBlock().Matches(ReadDiagnosticPage("FOAM310"))[index].Groups["code"].Value;
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Steps;

            public sealed record NotFound;
            public sealed record Gone;

            public sealed class HandwrittenLoad : IStep<int>
            {
                private static readonly Plan<HandwrittenLoad, int> s_plan = new(
                    PlanNode.LeafAsync<HandwrittenLoad, int>(
                        static (ref step, _) => step.Execute(),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute() => new((Result<int>)Error(new NotFound()));
            }

            [Step] public partial record Create
            {
                private int Execute() => 1;
            }

            [Step] public partial record Read
            {
                private IStep<int> Execute() => {{snippet}}
            }
            """);
        test.Add(ImplicitUsings, "Usings.cs");

        await AssertRecoveryDiagnostics(test, expected);
    }

    [Theory]
    [InlineData("In a guard", true, "FOAM306")]
    [InlineData("In a guard", false, null)]
    [InlineData("In a logging arm", true, "FOAM306")]
    [InlineData("In a logging arm", false, null)]
    [InlineData("In a method argument", true, "FOAM306")]
    [InlineData("In a method argument", false, null)]
    public async Task ErrorParameter_Should_RequireAPatternVariable_When_CompilingTheDiagnosticPage(
        string example,
        bool wrong,
        string? expected)
    {
        var row = ReadDiagnosticPage("FOAM306")
            .Split('\n')
            .Single(line => line.StartsWith($"| {example} ", StringComparison.Ordinal));
        var arm = row.Split('|')[wrong ? 2 : 3].Trim().Trim('`');
        var handler = example switch
        {
            "In a guard" => $"OrElse(error => error switch {{ {arm} => Ok(1), _ => error }})",
            "In a logging arm" => $"MapError(error => error switch {{ {arm}, _ => error }})",
            _ => $"OrElse(error => error switch {{ {arm}, _ => error }})"
        };
        var test = RecoveryExample(handler);
        Assert.DoesNotContain(
            test.Compilation.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Id == "CS1061");
        await AssertRecoveryDiagnostics(test, expected);
    }

    [Theory]
    [InlineData("FOAM204", 1)]
    [InlineData("FOAM204", 3)]
    [InlineData("FOAM204", 5)]
    [InlineData("FOAM204", 7)]
    [InlineData("FOAM212", 0)]
    [InlineData("FOAM212", 1)]
    [InlineData("FOAM508", 1)]
    [InlineData("FOAM508", 3)]
    public async Task DiagnosticPage_Should_CompileTheCorrectedExample_When_UsingTheFactories(string page, int index)
    {
        // arrange
        var test = new CompilationTest(ImplicitUsings);
        test.Add(ChapterBlock().Matches(ReadDiagnosticPage(page))[index].Groups["code"].Value, "Example.cs");

        // act & assert
        await AssertRecoveryDiagnostics(test, null);
    }

    [Theory]
    [InlineData("record WithLabel", 0, "FOAM107")]
    [InlineData("record WithLabel", 1, null)]
    [InlineData("record CheckQuantity", 0, "FOAM107")]
    [InlineData("record CheckQuantity", 1, null)]
    public async Task ReservedErrorName_Should_MatchTheText_When_CompilingTheDiagnosticPage(
        string step,
        int index,
        string? expected)
    {
        // arrange
        var code = ChapterBlock()
            .Matches(ReadDiagnosticPage("FOAM107"))
            .Select(m => m.Groups["code"].Value)
            .Where(s => s.Contains(step, StringComparison.Ordinal))
            .ElementAt(index);
        var test = new CompilationTest(ImplicitUsings);
        test.Add(code, "Example.cs");

        // act & assert
        await AssertRecoveryDiagnostics(test, expected);
    }

    [Theory]
    [InlineData("IStep<int>", "Own().Map(project => project.Id)", "FOAM201")]
    [InlineData("IStep<Project>", "Own()", "FOAM201,FOAM212")]
    [InlineData("IStep<int>", "BuildLookup(Id).Map(project => project.Id)", "FOAM201")]
    [InlineData("IStep<Project>", "BuildLookup(Id)", "FOAM201,FOAM212")]
    [InlineData("IStep<int>", "ProjectQueries.BuildLookup(Id).Map(project => project.Id)", "FOAM212")]
    [InlineData("IStep<Project>", "ProjectQueries.BuildLookup(Id)", "FOAM212")]
    public async Task StepReturningHelper_Should_ReportTheDocumentedIds_When_TheBuildRuns(
        string type,
        string expression,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Projects.ProjectQueries;
            using static Projects.Steps;

            namespace Projects;

            public sealed record Project(int Id);

            public static class ProjectQueries
            {
                public static IStep<Project> BuildLookup(int id) => Steps.LoadProject(id);
            }

            [Step]
            public sealed partial record LoadProject(int Id)
            {
                private Result<Project> Execute() => Flow.Ok(new Project(Id));
            }

            [Step]
            public sealed partial record ReadProject(int Id)
            {
                private IStep<Project> Own() => Steps.LoadProject(Id);

                private {{type}} Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected.Split(','), run.GeneratorDiagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
        Assert.Single(await run.AnalyzeAsync(), d => d.Id == "FOAM206");
    }

    [Theory]
    [InlineData("_ => default", "FOAM201")]
    [InlineData("_ => (MyError)default", null)]
    public async Task ErrorMapping_Should_RequireAResultType_When_CompilingTheDiagnosticPage(
        string arm,
        string? expected)
    {
        Assert.Contains($"`{arm}`", ReadDiagnosticPage("FOAM201"), StringComparison.Ordinal);
        await AssertRecoveryDiagnostics(RecoveryExample($"MapError(error => error switch {{ {arm} }})"), expected);
    }

    private static CompilationTest RecoveryExample(string handler)
        => new(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Steps;

            public sealed record NotFound(int Id);
            public readonly record struct MyError;

            [Step] public partial record Load(int Id)
            {
                private Result<int> Execute() => Error(new NotFound(Id));
            }

            [Step] public partial record CreateFrom(object Error)
            {
                private int Execute() => 1;
            }

            [Step] public partial record Read(int Id)
            {
                private static MyError LogAndTranslate(object error)
                {
                    System.Console.WriteLine(error);
                    return new MyError();
                }

                private IStep<int> Execute() => Load(Id).{{handler}};
            }
            """);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task InvalidNodeCollection_Should_CompileTheSwitchExamples_When_UsingTheDiagnosticPage(int index)
    {
        var snippet = ChapterBlock().Matches(ReadDiagnosticPage("FOAM913"))[index].Groups["code"].Value;
        if (index == 0)
        {
            snippet =
                """
                    using System;
                    using Foam;

                    try
                    {
                    """
                + "\n"
                + snippet[(snippet.IndexOf("var source", StringComparison.Ordinal))..]
                + "\n"
                + """
                    }
                    catch (ArgumentException error)
                    {
                        Console.WriteLine((string)error.Data["foam.code"]!);
                    }
                    """;
        }

        var output = await CompileAndRunAsync(new Dictionary<string, string> { ["Program.cs"] = snippet });
        Assert.Equal(index == 0 ? "FOAM913\n" : "1\n", output);
    }

    private static string ReadDiagnosticPage(string id) => Read($"diagnostics/{id.ToLowerInvariant()}");

    private static async Task AssertRecoveryDiagnostics(CompilationTest test, string? expected)
    {
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        if (expected is null)
        {
            run.AssertValid();
            Assert.Empty(diagnostics);
        }
        else
        {
            Assert.Equal(expected.Split(','), diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
        }
    }
}
