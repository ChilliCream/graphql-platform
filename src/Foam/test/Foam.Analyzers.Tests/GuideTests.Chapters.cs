using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    [Fact]
    public async Task Readme_Should_RunTheCheckedRename_When_UsingTheProjectsModel()
    {
        // arrange
        var chapter = ReadReadme();
        var files = ExampleFiles("Projects");
        files["RenameProject.cs"] = Assert.Single(ChapterBlock().Matches(chapter)).Groups["code"].Value;
        var expected = Assert.Single(OutputBlock().Matches(chapter)).Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(files);

        // assert
        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task ProjectsExample_Should_PrintTheOutputOfTheReadme_When_Executed()
    {
        // arrange
        var expected = Assert.Single(OutputBlock().Matches(ReadReadme())).Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(ExampleFiles("Projects"));

        // assert
        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task TransactionsExample_Should_OpenALeaseForEachRequest_When_Executed()
    {
        // act
        var output = await CompileAndRunAsync(ExampleFiles("Transactions"), withResilience: true);

        // assert
        Assert.Equal(
            """
            1: Existing (begin, find, commit, release)
            2: New (begin, begin, find, stage, commit, release)
            3: invalid name (begin, find, release)
            4: commit failed (begin, find, stage, commit, release)
            Project 4 persisted: False

            """.ReplaceLineEndings("\n"),
            output);
    }

    [Fact]
    public async Task RunningSteps_Should_BindTheGeneratedValidateOnStart_When_CompilingTheStartupExamples()
    {
        // arrange
        var examples = GuideExample
            .ReadAll(Read("running-steps"))
            .Where(example => example.Code.Contains("ValidateOnStart();", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, examples.Length);
        var calls = new List<string?>();

        // act
        foreach (var example in examples)
        {
            var run = CreateGuideProject("running-steps").AddExample(example.Code).Compile(withImplementationOutput: true).Run();
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
            var tree = run.Output.SyntaxTrees.Single(t => t.FilePath == "Example.cs");
            var model = run.Output.GetSemanticModel(tree);
            calls.AddRange(
                (await tree.GetRootAsync(TestContext.Current.CancellationToken))
                    .DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Where(n => n.Expression.ToString().EndsWith("ValidateOnStart", StringComparison.Ordinal))
                    .Select(n => model.GetSymbolInfo(n, TestContext.Current.CancellationToken).Symbol?.ContainingType.Name));
        }

        // assert
        // The library's own method also compiles, but it has no steps to check and fails the start.
        Assert.Equal(["FoamApplicationExtensions", "FoamApplicationExtensions"], calls);
    }

    [Fact]
    public void DiagnosticPage_Should_QuoteTheFactory_When_TheConstructorOmitsItsRequirements()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM201");
        var section = page.Split("## A referenced step's constructor cannot be verified\n", StringSplitOptions.None)[1]
            .Split("\n## ", StringSplitOptions.None)[0];
        var examples = ChapterBlock().Matches(section);
        var quote = Assert.Single(OutputBlock().Matches(section)).Groups["text"].Value.TrimEnd();
        var library = new CompilationTest(examples[0].Groups["code"].Value, "Library").Run();
        var consumer = new CompilationTest(examples[1].Groups["code"].Value, reference: library.EmitReference());

        // act
        var run = consumer.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Equal(quote, issue.GetMessage());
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

    [Theory]
    [InlineData("FOAM405", 0, 2)]
    [InlineData("FOAM406", 0, 2)]
    [InlineData("FOAM407", 0)]
    [InlineData("FOAM408", 0, 2, 4)]
    [InlineData("FOAM409", 0, 2)]
    public async Task ConditionAttributePage_Should_ReportOnlyTheWrongExamples_When_CompilingEachExample(
        string id,
        params int[] wrong)
    {
        // arrange
        var page = ReadDiagnosticPage(id);
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var quoted = OutputBlock().Matches(page).Select(m => m.Groups["text"].Value.TrimEnd()).ToArray();
        var messages = new List<string>();
        var reported = new List<int>();

        // act
        foreach (var (index, example) in examples.Index())
        {
            var run = new CompilationTest(example).Run();
            // A page can show how to suppress a warning.
            var issues = (await run.AnalyzeAsync()).Where(static issue => !issue.IsSuppressed).ToArray();
            if (issues.Length == 0)
            {
                Assert.DoesNotContain(
                    run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                    static issue => issue.Severity >= DiagnosticSeverity.Warning);
                continue;
            }

            var issue = Assert.Single(issues);
            Assert.Equal(id, issue.Id);
            messages.Add(issue.GetMessage());
            reported.Add(index);
        }

        // assert
        Assert.Equal(wrong.Length * 2, examples.Length);
        Assert.Equal(wrong, reported);
        Assert.NotEmpty(quoted);
        Assert.Equal(quoted, messages.Take(quoted.Length));
    }

    [Fact]
    public async Task GuardedStepPage_Should_QuoteTheMessage_When_RunningOutsideAComposition()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM410");
        var examples = ChapterBlock().Matches(page).Select(match => match.Groups["code"].Value).ToArray();
        var quoted = OutputBlock().Matches(page).Select(match => match.Groups["text"].Value.TrimEnd()).ToArray();
        var issues = new List<Diagnostic[]>();

        // act
        foreach (var example in examples.Skip(1))
        {
            var test = new CompilationTest(
                examples[0],
                withTesting: true,
                withHotChocolate: example.Contains("[MutationType]", StringComparison.Ordinal));
            test.Add(example, "Example.cs");
            var run = test.Run();
            run.AssertValid();
            issues.Add(await run.AnalyzeAsync());
        }

        // assert
        Assert.Equal([1, 0, 1, 1, 0, 1, 0, 1, 0], issues.Select(static found => found.Length));
        Assert.All(issues.SelectMany(static found => found), issue => Assert.Equal("FOAM410", issue.Id));
        Assert.Equal(quoted, new[] { issues[0][0].GetMessage(), issues[5][0].GetMessage(), issues[7][0].GetMessage() });
    }

    [Fact]
    public async Task MessageConditionPage_Should_QuoteTheMessage_When_TheResultRequiresACheck()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM603");
        var section = page.Split("## The message result requires a fact\n", StringSplitOptions.None)[1]
            .Split("\n# ", StringSplitOptions.None)[0];
        var examples = ChapterBlock().Matches(section);
        var quote = Assert.Single(OutputBlock().Matches(section)).Groups["text"].Value.TrimEnd();

        // act
        var rejected = new CompilationTest(examples[0].Groups["code"].Value, withMocha: true).Run();
        var repaired = new CompilationTest(examples[1].Groups["code"].Value, withMocha: true).Run();

        // assert
        var issue = Assert.Single(await rejected.AnalyzeAsync());
        Assert.Equal(("FOAM603", quote), (issue.Id, issue.GetMessage()));
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Fact]
    public void LanguageVersionPage_Should_QuoteTheMessage_When_TheProjectUsesTheVersionOfThePage()
    {
        // arrange
        var quoted = Assert.Single(OutputBlock().Matches(ReadDiagnosticPage("FOAM702"))).Groups["text"].Value.TrimEnd();
        var test = new CompilationTest(
            "[Foam.Step] public partial record Read { private int Execute() => 1; }",
            languageVersion: LanguageVersion.CSharp14);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM702", issue.Id);
        Assert.Equal(quoted, issue.GetMessage());
    }

    [Fact]
    public async Task SelfCallingMethodPage_Should_ReportOnlyTheFirstExample_When_CompilingEachExample()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM604");
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var quoted = Assert.Single(OutputBlock().Matches(page)).Groups["text"].Value.TrimEnd();
        var issues = new List<Diagnostic>();

        // act
        foreach (var example in examples)
        {
            var test = new CompilationTest(example);
            // The tests have no reference to Hot Chocolate.
            test.Add(
                """
                namespace HotChocolate
                {
                    public sealed class GraphQLNameAttribute(string name) : System.Attribute
                    {
                        public string Name => name;
                    }
                }

                namespace HotChocolate.Types
                {
                    public sealed class MutationTypeAttribute : System.Attribute;
                }
                """,
                "HotChocolate.cs");
            var run = test.Run();
            run.AssertValid();
            issues.AddRange(await run.AnalyzeAsync());
        }

        // assert
        Assert.Equal(4, examples.Length);
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM604", issue.Id);
        Assert.Equal(quoted, issue.GetMessage());
        Assert.Contains("=> RenameProject(id, name);", examples[0], StringComparison.Ordinal);
        Assert.Contains("RenameProject RenameProject(", examples[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolverWithoutValuePage_Should_ReportOnlyTheFirstExample_When_CompilingEachExample()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM606");
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var quoted = Assert.Single(OutputBlock().Matches(page)).Groups["text"].Value.TrimEnd();
        var issues = new List<Diagnostic[]>();

        // act
        foreach (var example in examples)
        {
            var run = new CompilationTest(example, withHotChocolate: true).Run();
            run.AssertValid();
            issues.Add(await run.AnalyzeAsync());
        }

        // assert
        Assert.Equal([1, 0, 0], issues.Select(static found => found.Length));
        Assert.Equal("FOAM606", issues[0][0].Id);
        Assert.Equal(quoted, issues[0][0].GetMessage());
    }

    [Theory]
    [InlineData("FOAM402", 1, 3, 5, 7, 9, 11)]
    [InlineData("FOAM404", 1, 3)]
    [InlineData("FOAM501", 1, 4, 6, 8)]
    [InlineData("FOAM607", 1, 3, 5, 7, 9, 11)]
    public async Task DiagnosticPage_Should_ReportOnlyTheWrongExamples_When_CompilingEachExampleWithTheDeclarations(
        string id,
        params int[] wrong)
    {
        // arrange
        var page = ReadDiagnosticPage(id);
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var quoted = Assert.Single(OutputBlock().Matches(page)).Groups["text"].Value.TrimEnd();
        var withHotChocolate = page.Contains("using HotChocolate", StringComparison.Ordinal);
        var messages = new List<string>();
        var reported = new List<int>();

        // act
        foreach (var (index, example) in examples.Index().Skip(1))
        {
            var test = new CompilationTest(examples[0], withHotChocolate: withHotChocolate);
            test.Add(example, "Example.cs");
            var run = test.Run();
            var issues = await run.AnalyzeAsync();
            if (issues.Length == 0)
            {
                run.AssertValid();
                continue;
            }

            var issue = Assert.Single(issues);
            Assert.Equal(id, issue.Id);
            messages.Add(issue.GetMessage());
            reported.Add(index);
        }

        // assert
        Assert.Equal(wrong, reported);
        Assert.Contains(quoted, messages);
    }

    [Fact]
    public async Task AmbiguousCallPage_Should_ReportOnlyTheBareCalls_When_CompilingEachExample()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM202");
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var quoted = Assert.Single(OutputBlock().Matches(page)).Groups["text"].Value.TrimEnd();
        var messages = new List<string>();
        var reported = new List<int>();
        var declarations = "";

        // act
        foreach (var (index, example) in examples.Index())
        {
            // Each section starts with the declarations of its examples.
            if (!example.Contains("record Request", StringComparison.Ordinal))
            {
                declarations = example;
                continue;
            }

            var test = new CompilationTest(declarations);
            test.Add(example, "Example.cs");
            var run = test.Run(allowAuthoredErrors: true);
            var issues = await run.AnalyzeAsync();
            if (issues.Length == 0)
            {
                run.AssertValid();
                continue;
            }

            var issue = Assert.Single(issues);
            Assert.Equal("FOAM202", issue.Id);
            messages.Add(issue.GetMessage());
            reported.Add(index);
        }

        // assert
        Assert.Equal([1, 3, 6, 9], reported);
        Assert.Equal(quoted, messages[0]);
    }

    [Fact]
    public async Task UnknownStepPage_Should_QuoteTheMessage_When_ATopLevelCallOmitsNew()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM210");
        var source = ChapterBlock().Matches(page).Last().Groups["code"].Value;
        var bare = new CompilationTest(source.Replace("new LoadTitle(Id)", "LoadTitle(Id)", StringComparison.Ordinal));

        // act
        var rejected = await bare.Run(allowAuthoredErrors: true).AnalyzeAsync();
        var repaired = new CompilationTest(source).Run();

        // assert
        var issue = Assert.Single(rejected);
        Assert.Equal("FOAM210", issue.Id);
        Assert.Contains($"\n{issue.GetMessage()}\n", page, StringComparison.Ordinal);
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(16)]
    public async Task UnknownStepPage_Should_ReportOnlyTheWrongCall_When_CompilingTheTitleExamples(int index)
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM210");
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var declarations = new CompilationTest(examples[0]);
        if (index == 12)
        {
            declarations.Add(examples[11], "Documents.cs");
        }

        var wrong = declarations.Fork();
        wrong.Add(examples[index], "ShowTitle.cs");
        declarations.Add(examples[index + 1], "ShowTitle.cs");

        // act
        var rejected = await wrong.Run(allowAuthoredErrors: true).AnalyzeAsync();
        var repaired = declarations.Run();

        // assert
        var issue = Assert.Single(rejected);
        Assert.Equal("FOAM210", issue.Id);
        if (index is 1 or 9)
        {
            Assert.Contains($"\n{issue.GetMessage()}\n", page, StringComparison.Ordinal);
        }

        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Fact]
    public void UnnameableTypePage_Should_QuoteTheCompilerError_When_TheResultIsFileLocal()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM222");
        var source = ChapterBlock().Matches(page)[0].Groups["code"].Value;

        // act
        var diagnostics = new CompilationTest(source).Compilation.GetDiagnostics(TestContext.Current.CancellationToken);

        // assert
        var issue = Assert.Single(diagnostics, static d => d.Id == "CS9051");
        Assert.Contains($"\n{issue.Id}: {issue.GetMessage()}\n", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StepContractPage_Should_Compile_When_TheGeneratedStepIsInAReferencedProject()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM224");
        var examples = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        var library = new CompilationTest(examples[2], "Library").Run();

        // act
        var consumer = new CompilationTest(examples[3], reference: library.EmitReference()).Run();

        // assert
        consumer.AssertValid();
        Assert.Empty(await consumer.AnalyzeAsync());
    }

    [Theory]
    [InlineData("=> Transaction(Orders.Write.SaveBoth(First, Second))", "=> Orders.Write.SaveBoth(First, Second)", 1)]
    [InlineData(
        "[Requires<TransactionScope>]\n    public static partial class Write\n    {\n        [Step]",
        "public static partial class Write\n    {\n        [Step, Requires<TransactionScope>]",
        2)]
    public async Task RequireAScope_Should_ReportEachCall_When_TheScopeOrTheDeclarationIsMissing(
        string text,
        string replacement,
        int calls)
    {
        // arrange
        var example = Example("wrapping-steps", "", "record struct Save(int Id)");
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

    private static string ReadReadme()
        => File.ReadAllText(Path.Combine(FindFoamRoot(), "README.md")).ReplaceLineEndings("\n");

    [GeneratedRegex(@"^```csharp\n(?<code>.*?)\n^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex ChapterBlock();

    [GeneratedRegex(@"^```text( wrap)?\n(?<text>.*?)^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex OutputBlock();
}
