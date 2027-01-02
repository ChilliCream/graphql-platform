using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    private const string ImplicitUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    [Fact]
    public void Diagnostics_Should_DocumentEveryRule_When_AnalyzerAddsAnId()
    {
        // arrange
        var markdown = Read("diagnostics/index");
        var end = markdown.IndexOf("\n# Runtime errors\n", StringComparison.Ordinal);
        Assert.True(end > 0, "The runtime errors must follow the analyzer rules in the catalog.");
        // MSBuild reports the ids of the build files, so they have no descriptor.
        var targets = File.ReadAllText(Path.Combine(FindFoamRoot(), "src", "Foam", "buildTransitive", "Foam.targets"));
        var ids = typeof(Errors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(static field => field.GetValue(null))
            .OfType<DiagnosticDescriptor>()
            .Select(static rule => rule.Id)
            .Concat(TargetCode().Matches(targets).Select(static match => match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);

        // act
        var documented = CatalogRow()
            .Matches(markdown[..end])
            .Select(static match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        // assert
        Assert.Empty(ids.Except(documented, StringComparer.Ordinal));
        Assert.Empty(documented.Except(ids, StringComparer.Ordinal));
    }

    [Fact]
    public void ReleaseTable_Should_UseDescriptorTitles_When_ARuleIsListed()
    {
        // arrange
        var foamRoot = FindFoamRoot();
        var path = Path.Combine(foamRoot, "src", "Foam.Analyzers", "AnalyzerReleases.Unshipped.md");
        var rows = File.ReadLines(path).Select(static line => line.Trim()).ToHashSet(StringComparer.Ordinal);

        // act
        var expectedRows = typeof(Errors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(static field => field.GetValue(null))
            .OfType<DiagnosticDescriptor>()
            .Select(static rule =>
                $"{rule.Id} | {rule.Category} | {rule.DefaultSeverity} | {rule.Title.ToString(CultureInfo.InvariantCulture)}"
            );

        // assert
        Assert.All(expectedRows, row => Assert.Contains(row, rows));
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task FirstStep_Should_PrintTheDocumentedOutput_When_ReadInOrder(string syntax)
    {
        // arrange
        var page = Read("first-step");
        var examples = GuideExample.ReadAll(page).Where(example => example.Syntax.Length == 0 || example.Syntax == syntax).ToArray();
        var program = Array.FindIndex(examples, example => example.Code.Contains("new StepExecutor", StringComparison.Ordinal));
        // The page tells the reader to write everything before the program into Projects.cs.
        var steps = string.Join("\n\n", examples.Take(program).Select(example => example.Code));
        var files = new Dictionary<string, string> { ["Projects.cs"] = steps, ["Program.cs"] = examples[program].Code };
        var readOnly = new Dictionary<string, string>
        {
            ["Projects.cs"] = steps,
            ["Program.cs"] = WithReadOnlyProject(examples[program].Code)
        };
        var expected = Assert.Single(OutputBlock().Matches(page)).Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(files);
        var readOnlyOutput = await CompileAndRunAsync(readOnly);

        // assert
        Assert.Equal(expected, output);
        // No step reads the flag yet.
        Assert.Contains("The first call still prints `Renamed to Launch`", page, StringComparison.Ordinal);
        Assert.Equal(expected, readOnlyOutput);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Conditions_Should_DenyTheReadOnlyProject_When_ContinuingTheFirstStep(string syntax)
    {
        // arrange
        var program = WithDeniedArm(Example("first-step", "", "new StepExecutor"));

        // act
        var writable = await RunProgramAsync(TutorialProject(syntax, isChecked: true).AddExample(program).Compile());
        var readOnly = await RunProgramAsync(
            TutorialProject(syntax, isChecked: true).AddExample(WithReadOnlyProject(program)).Compile());

        // assert
        Assert.Equal("Renamed to Launch\nCannot find 99\n", writable);
        Assert.Equal("Read-only project\nCannot find 99\n", readOnly);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Conditions_Should_ReportBothErrors_When_TheCheckIsMissing(string syntax)
    {
        // arrange
        var program = WithDeniedArm(Example("first-step", "", "new StepExecutor"));
        var test = TutorialProject(syntax, isChecked: false).AddExample(program).Compile();

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issue = Assert.Single(await run.AnalyzeAsync());
        var compiler = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);

        // assert
        Assert.Equal("FOAM401", issue.Id);
        Assert.StartsWith(DocumentedMessage("conditions/index"), $"error {issue.Id}: {issue.GetMessage()}", StringComparison.Ordinal);
        // Without the check, the operation cannot return AccessDenied, so the arm for it does not compile either.
        Assert.Equal("CS8121", Assert.Single(compiler).Id);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Conditions_Should_RequireAnArmForTheDenial_When_TheOperationChecksTheProject(string syntax)
    {
        // arrange
        var program = Example("first-step", "", "new StepExecutor");
        var test = TutorialProject(syntax, isChecked: true).AddExample(program).Compile();

        // act
        var run = test.Run();
        var compiler = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);

        // assert
        var issue = Assert.Single(compiler);
        Assert.Equal("CS8509", issue.Id);
        Assert.Contains("AccessDenied", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task MissingConditionPage_Should_MatchTheDiagnostic_When_TheCheckIsMissing(string syntax)
    {
        // arrange
        var correct = Example("diagnostics/foam401", syntax, "Rename(project, Name)");
        var missing = string.Join('\n', correct.Split('\n').Where(line => !line.Contains("CanWrite", StringComparison.Ordinal)));
        Assert.NotEqual(correct, missing);

        // act
        var issue = Assert.Single(await Compile(missing).Run().AnalyzeAsync());
        var repaired = Compile(correct).Run();

        // assert
        Assert.Equal("FOAM401", issue.Id);
        Assert.StartsWith(DocumentedMessage("diagnostics/foam401"), $"error {issue.Id}: {issue.GetMessage()}", StringComparison.Ordinal);
        Assert.Equal("ProjectTracker.Projects.Write.Rename", issue.Properties["foam.step"]);
        Assert.Equal("Project", issue.Properties["foam.input"]);
        Assert.Equal("global::ProjectTracker.Writable", issue.Properties["foam.fact"]);
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());

        CompilationTest Compile(string expression)
            => CreateGuideProject("diagnostics/foam401")
                .AddComposition("RenameChecked(int Id, string Name)", "Project", expression)
                .Compile();
    }

    [Theory]
    [InlineData(0, "FOAM207,FOAM209")]
    [InlineData(1, null)]
    [InlineData(2, "FOAM207")]
    [InlineData(3, null)]
    [InlineData(4, "FOAM207")]
    [InlineData(5, null)]
    public async Task DirectExecutionPage_Should_ReportTheDocumentedErrors_When_CompilingEachExample(
        int index,
        string? expected)
    {
        var snippet = ChapterBlock().Matches(ReadDiagnosticPage("FOAM207"))[index].Groups["code"].Value;

        await AssertRecoveryDiagnostics(new CompilationTest(snippet, withMocha: true), expected);
    }

    [Theory]
    [InlineData("FOAM108", "public static partial class Clients")]
    [InlineData("FOAM201", "bool Validate)")]
    [InlineData("FOAM201", "bool Validate, string Email)")]
    [InlineData("FOAM201", "public sealed partial record Validate(string Name, string City)")]
    [InlineData("FOAM201", "public sealed partial record FindTask(string Key)")]
    [InlineData("FOAM201", "internal static IStep<string> GetName(int id)", "FOAM206")]
    [InlineData("FOAM201", "public sealed partial record ReserveAll(List<dynamic> Quantities)")]
    [InlineData("FOAM201", "public sealed partial record SelectQuantity(bool UseReadQuantity)", null, 2)]
    [InlineData("FOAM204", "public sealed partial record Validate(string Order)")]
    [InlineData("FOAM204", "public sealed partial record FindTaskCount(int Id)")]
    [InlineData("FOAM206", "public static double Total(this Box box)")]
    [InlineData("FOAM206", "GetProjectName.Error error")]
    [InlineData("FOAM210", "public sealed partial record CheckInitiative(")]
    [InlineData("FOAM210", "public sealed partial record CheckProject(")]
    [InlineData("FOAM222", "internal partial record Read")]
    [InlineData("FOAM222", "let row = ")]
    [InlineData("FOAM222", "let d = ")]
    [InlineData("FOAM222", "record ReadDraftId(int Id)", null, 0)]
    [InlineData("FOAM222", "record FindDraft(int Id)", null, 0)]
    [InlineData("FOAM222", "sealed record Row;")]
    [InlineData("FOAM224", "public sealed record HandC(")]
    [InlineData("FOAM229", "public sealed partial record Job(string? Name)")]
    [InlineData("FOAM230", "public sealed partial record ReadProject(int Id)")]
    [InlineData("FOAM301", "public sealed partial record CheckProjectArchive(bool Archived)")]
    [InlineData("FOAM505", "public sealed partial record Echo<T>(")]
    [InlineData("FOAM505", "public sealed partial record CheckOwner<T>(")]
    [InlineData("FOAM505", "public sealed partial record GetTypeName<T>")]
    public async Task DiagnosticPage_Should_QuoteTheMessage_When_CompilingTheExamples(
        string id,
        string marker,
        string? alsoInEditor = null,
        int repairs = 1)
    {
        // arrange
        var page = ReadDiagnosticPage(id);
        var snippets = ChapterBlock()
            .Matches(page)
            .Select(m => m.Groups["code"].Value)
            .Where(code => code.Contains(marker, StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(1 + repairs, snippets.Length);
        // C# marks a type that contains 'dynamic' with this attribute.
        var dynamic = MetadataReference.CreateFromFile(
            typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location);
        var tests = snippets.Select(snippet => new CompilationTest(snippet, withMocha: true)).ToArray();
        foreach (var test in tests)
        {
            test.AddReference(dynamic);
        }

        // act
        var diagnostics = await tests[0].Run(allowAuthoredErrors: true).AnalyzeAsync();
        var repaired = tests[1..].Select(static test => test.Run()).ToArray();

        // assert
        Assert.Equal(alsoInEditor is null ? [id] : [id, alsoInEditor], diagnostics.Select(static issue => issue.Id));
        Assert.Contains($"\n{diagnostics.First().GetMessage()}\n", page, StringComparison.Ordinal);
        foreach (var run in repaired)
        {
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
        }
    }

    [Theory]
    [InlineData("BlockJob")]
    [InlineData("HelperJob")]
    [InlineData("ConditionalJob")]
    public async Task IfNullPage_Should_ShowTheRepair_When_TheFactoryHidesTheError(string marker)
    {
        // arrange
        var snippets = ChapterBlock()
            .Matches(ReadDiagnosticPage("FOAM229"))
            .Select(match => match.Groups["code"].Value)
            .Where(code => code.Contains($"record {marker}(", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, snippets.Length);

        // act
        var wrong = new CompilationTest(snippets[0]).Run();
        var correct = new CompilationTest(snippets[1]).Run();

        // assert
        Assert.Equal(["FOAM229"], (await wrong.AnalyzeAsync()).Select(static issue => issue.Id));
        correct.AssertValid();
        Assert.Empty(await correct.AnalyzeAsync());
    }

    [Theory]
    [InlineData("Drafts")]
    [InlineData("ProjectRules")]
    [InlineData("Features")]
    [InlineData("ProjectKey")]
    public async Task UnexpectedOperationPage_Should_RecommendTheCast_When_AnotherGeneratorAddsCode(string marker)
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM206");
        var snippets = ChapterBlock()
            .Matches(page)
            .Select(m => m.Groups["code"].Value)
            .Where(code => code.Contains(marker, StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(3, snippets.Length);

        // act
        var diagnostic = Assert.Single(await AddGenerated(snippets[1]).AnalyzeAsync());
        var repaired = AddGenerated(snippets[2]);

        // assert
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains($"\n{diagnostic.GetMessage()}\n", page, StringComparison.Ordinal);
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());

        RunResult AddGenerated(string code) => RunBeforeOtherGenerator(code, snippets[0]);
    }

    [Fact]
    public async Task UnexpectedOperationPage_Should_ExplainBothFixes_When_AnotherGeneratorDeclaresTheTypeArgument()
    {
        // arrange
        var page = ReadDiagnosticPage("FOAM206");
        var snippets = ChapterBlock()
            .Matches(page)
            .Select(m => m.Groups["code"].Value)
            .Where(code => code.Contains("Summary", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(3, snippets.Length);
        var withObject = snippets[1].Replace("Keep<Summary>(", "Keep<object>(", StringComparison.Ordinal);

        // act
        var diagnostic = Assert.Single(await RunBeforeOtherGenerator(snippets[1], snippets[0]).AnalyzeAsync());
        var declared = RunBeforeOtherGenerator(snippets[2], snippets[0]);
        var known = RunBeforeOtherGenerator(withObject, snippets[0]);

        // assert
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains($"\n{diagnostic.GetMessage()}\n", page, StringComparison.Ordinal);
        foreach (var repaired in new[] { declared, known })
        {
            repaired.AssertValid();
            Assert.Empty(await repaired.AnalyzeAsync());
        }
    }

    // Foam runs before the output of the other generator is there.
    private static RunResult RunBeforeOtherGenerator(string code, string generated)
    {
        var run = new CompilationTest(code).Run(allowAuthoredErrors: true);
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
            generated,
            (Microsoft.CodeAnalysis.CSharp.CSharpParseOptions)run.Output.SyntaxTrees[0].Options);
        return run with { Output = run.Output.AddSyntaxTrees(tree) };
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RuntimePlans_Should_PrintTheDocumentedResults_When_InspectingAndRewriting(int index)
    {
        // arrange
        var chapter = File
            .ReadAllText(Path.Combine(s_repositoryRoot, "docs", "foam", "runtime-plans.md"))
            .ReplaceLineEndings("\n");
        var programs = ChapterBlock().Matches(chapter);
        var outputs = OutputBlock().Matches(chapter);
        Assert.Equal(2, programs.Count);
        Assert.Equal(2, outputs.Count);

        var example = programs[index].Groups["code"].Value;
        var files = new Dictionary<string, string> { ["Program.cs"] = example };
        var expected = outputs[index].Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(files);

        // assert
        Assert.Equal(expected, output);
    }

    // The project of the reader after "Your First Step" and "Conditions", without the types that the other pages assume.
    private static GuideProject TutorialProject(string syntax, bool isChecked)
        => new GuideProject()
            .AddDeclarations(GuideExample.ReadAll(Read("first-step")), syntax)
            .AddDeclarations(GuideExample.ReadAll(Read("conditions/index")), syntax)
            .AddComposition(
                "RenameProject(int Id, string Name)",
                "Project",
                GuideExample
                    .ReadAll(Read("conditions/index"))
                    .First(example => example.Syntax == syntax && example.Ids.Length == (isChecked ? 0 : 1))
                    .Code.Replace(" // FOAM401", "", StringComparison.Ordinal));

    private static string WithReadOnlyProject(string program)
    {
        const string writable = "store.Save(new Project(1, \"Draft\", Writable: true));";
        Assert.Contains(writable, program, StringComparison.Ordinal);
        return program.Replace(writable, Example("first-step", "", "Writable: false"), StringComparison.Ordinal);
    }

    private static string WithDeniedArm(string program)
    {
        const string arm = "AccessDenied => \"Read-only project\"";
        const string next = "ProjectNotFound missing =>";
        Assert.Contains($"`{arm}`", Read("conditions/index"), StringComparison.Ordinal);
        Assert.Contains(next, program, StringComparison.Ordinal);
        return program.Replace(next, $"{arm},\n            {next}", StringComparison.Ordinal);
    }

    // A page quotes the start of a message, up to the part that suggests a fix.
    private static string DocumentedMessage(string page)
        => Assert.Single(OutputBlock().Matches(Read(page))).Groups["text"].Value.TrimEnd();

    private static async Task<string> CompileAndRunAsync(Dictionary<string, string> files, bool withResilience = false)
    {
        var test = new CompilationTest(
            ImplicitUsings,
            outputKind: OutputKind.ConsoleApplication,
            withResilience: withResilience);
        AddDependencyInjection(test);
        test.AddReference(
            MetadataReference.CreateFromFile(typeof(System.Diagnostics.ActivitySource).Assembly.Location));
        foreach (var (path, source) in files)
        {
            test.Add(source, path);
        }

        return await RunProgramAsync(test);
    }

    private static async Task<string> RunProgramAsync(CompilationTest test)
    {
        var run = test.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());

        // Capture only this program's output, without redirecting the test process's Console.
        var output = run.Output.AddSyntaxTrees(
            Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
                """
                public static class Console
                {
                    public static string Output = "";
                    public static void WriteLine(string text) => Output += text + "\n";
                }
                """,
                (Microsoft.CodeAnalysis.CSharp.CSharpParseOptions)run.Output.SyntaxTrees.First().Options));
        using var stream = new MemoryStream();
        var emit = output.Emit(stream);
        Assert.Empty(emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var assembly = Assembly.Load(stream.ToArray());
        assembly.EntryPoint!.Invoke(null, [Array.Empty<string>()]);
        return (string)assembly.GetType("Console")!.GetField("Output")!.GetValue(null)!;
    }

    private static void AddDependencyInjection(CompilationTest test)
    {
        test.AddReference(
            MetadataReference.CreateFromFile(
                typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location));
        test.AddReference(
            MetadataReference.CreateFromFile(
                typeof(Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions)
                    .Assembly
                    .Location));
    }

    private static string Read(string page)
        => File.ReadAllText(Path.Combine(s_guideFolder, page + ".md")).ReplaceLineEndings("\n");

    private static string FindFoamRoot()
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Foam.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"Could not find Foam.slnx above '{AppContext.BaseDirectory}'.");
    }

    [GeneratedRegex(@"^\| \[(FOAM\d{3})\]\([^)]+\) \|", RegexOptions.Multiline)]
    private static partial Regex CatalogRow();

    [GeneratedRegex(@"\bCode=""(FOAM\d{3})""")]
    private static partial Regex TargetCode();
}
