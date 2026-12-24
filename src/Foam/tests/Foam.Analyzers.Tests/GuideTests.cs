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
        var markdown = Read("diagnostics/README");
        var start = markdown.IndexOf("\n## Catalog\n", StringComparison.Ordinal);
        var end = markdown.IndexOf("\n### FOAM9xx: Runtime errors\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "The diagnostic catalog must have a '## Catalog' heading.");
        Assert.True(end > start, "The runtime errors must follow the analyzer rules in the catalog.");
        var ids = typeof(Errors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(static field => field.GetValue(null))
            .OfType<DiagnosticDescriptor>()
            .Select(static rule => rule.Id)
            .ToHashSet(StringComparer.Ordinal);

        // act
        var documented = CatalogRow()
            .Matches(markdown[start..end])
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

    [Fact]
    public async Task Composition_Should_CompileEveryExample_When_UsingTheTutorialModel()
    {
        // arrange
        var test = new CompilationTest(ImplicitUsings);
        AddTutorialSources(test, Read("getting-started"));
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            namespace Projects;
            public sealed record EditRejected(int Id);

            [Step] public partial record CreateProject(int Id)
            {
                private Result<Project> Execute() => Ok(new Project(Id, "New", true));
            }
            """,
            "Create.cs");
        var examples = MethodBlock().Matches(Read("composition"));
        for (var i = 0; i < examples.Count; i++)
        {
            test.Add(
                $$"""
                using Foam;
                using static Foam.Flow;
                namespace Projects;
                [Step] public partial record Example{{i}}(int Id, string Name)
                {
                    {{examples[i].Groups["code"].Value}}
                }
                """,
                $"Example{i}.cs");
        }

        // act
        var result = test.Run();

        // assert
        Assert.True(examples.Count >= 10);
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
    }

    [Fact]
    public async Task GettingStarted_Should_RunAtEachCheckpoint_When_ReadInOrder()
    {
        // arrange
        var files = new Dictionary<string, string>();
        var outputs = new List<string>();
        var markdown = Read("getting-started");
        var expected = OutputBlock().Matches(markdown).Take(4).Select(m => m.Groups["text"].Value);

        // act
        foreach (Match match in CodeBlock().Matches(markdown))
        {
            var path = match.Groups["file"].Value;
            files[path] = match.Groups["code"].Value;
            if (path == "Program.cs")
            {
                outputs.Add(await CompileAndRunAsync(files));
            }
        }

        // assert
        Assert.Equal(4, outputs.Count);
        Assert.Equal(expected, outputs);
    }

    [Fact]
    public async Task GettingStarted_Should_ReportBothDocumentedErrors_When_TheCheckIsRemoved()
    {
        // arrange
        var markdown = Read("getting-started");
        var test = new CompilationTest(ImplicitUsings, outputKind: OutputKind.ConsoleApplication);
        AddTutorialSources(test, markdown, omitCheck: true);
        var program = CodeBlock().Matches(markdown).Last(m => m.Groups["file"].Value == "Program.cs");
        test.Add(program.Groups["code"].Value, "Program.cs");
        var expected = OutputBlock().Matches(markdown).Last().Groups["text"].Value.TrimEnd().Split('\n');
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        var run = test.Run();
        var diagnostics = (await run.AnalyzeAsync())
            .Concat(run.Output.GetDiagnostics(cancellationToken))
            .Where(d => d.Severity >= DiagnosticSeverity.Warning)
            .Select(d =>
            {
                var location = d.Location.GetLineSpan();
                var start = location.StartLinePosition;
                var severity = d.Severity.ToString().ToLowerInvariant();
                return $"{location.Path}({start.Line + 1},{start.Character + 1}): {severity} {d.Id}: {d.GetMessage()}";
            });

        // assert
        Assert.Equal(expected, diagnostics);
    }

    [Fact]
    public async Task MissingConditionPage_Should_MatchTheDiagnostic_When_TheCheckIsMissing()
    {
        // arrange
        var page = Read("diagnostics/FOAM401");
        var snippets = ChapterBlock().Matches(page).Select(m => m.Groups["code"].Value).ToArray();
        Assert.Equal(3, snippets.Length);
        var uncheckedPlan = new CompilationTest(snippets[0]);
        uncheckedPlan.Add(snippets[1], "SaveProject.cs");
        var checkedPlan = new CompilationTest(snippets[0]);
        checkedPlan.Add(snippets[2], "SaveProject.cs");

        // act
        var diagnostic = Assert.Single(await uncheckedPlan.Run().AnalyzeAsync());
        var repaired = checkedPlan.Run();

        // assert
        Assert.Equal("FOAM401", diagnostic.Id);
        Assert.Equal(Assert.Single(OutputBlock().Matches(page)).Groups["text"].Value.Trim(), diagnostic.GetMessage());
        Assert.Equal("Projects.Save", diagnostic.Properties["foam.step"]);
        Assert.Equal("Project", diagnostic.Properties["foam.input"]);
        Assert.Equal("global::Projects.Writable", diagnostic.Properties["foam.fact"]);
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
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
    [InlineData("FOAM201", "bool Validate)")]
    [InlineData("FOAM201", "bool Validate, string Email)")]
    [InlineData("FOAM201", "public sealed partial record Validate(string Name, string City)")]
    [InlineData("FOAM204", "public sealed partial record Validate(string Order)")]
    [InlineData("FOAM206", "public static double Total(this Box box)")]
    public async Task HiddenOperationPage_Should_MatchTheDiagnostic_When_TheCallIsBare(string id, string marker)
    {
        // arrange
        var page = ReadDiagnosticPage(id);
        var snippets = ChapterBlock()
            .Matches(page)
            .Select(m => m.Groups["code"].Value)
            .Where(code => code.Contains(marker, StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, snippets.Length);
        var bare = new CompilationTest(snippets[0]);
        var qualified = new CompilationTest(snippets[1]);

        // act
        var diagnostic = Assert.Single(await bare.Run(allowAuthoredErrors: true).AnalyzeAsync());
        var repaired = qualified.Run();

        // assert
        Assert.Equal(id, diagnostic.Id);
        Assert.Contains($"\n{diagnostic.GetMessage()}\n", page, StringComparison.Ordinal);
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Fact]
    public async Task RuntimePlans_Should_PrintTheDocumentedResults_When_InspectingAndRewriting()
    {
        // arrange
        var chapter = Read("runtime-plans");
        var example = Assert.Single(ChapterBlock().Matches(chapter)).Groups["code"].Value;
        var files = new Dictionary<string, string> { ["Program.cs"] = example };
        var expected = Assert.Single(OutputBlock().Matches(chapter)).Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(files);

        // assert
        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task Mocha_Should_CompileEveryExample_When_UsingTheProjectStore()
    {
        // arrange
        var chapter = Read("mocha");
        var test = new CompilationTest(ImplicitUsings, outputKind: OutputKind.ConsoleApplication, withMocha: true);
        test.AddReference(
            MetadataReference.CreateFromFile(
                typeof(Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions)
                    .Assembly
                    .Location));
        var files = CodeBlock().Matches(chapter);
        foreach (Match file in files)
        {
            test.Add(file.Groups["code"].Value, file.Groups["file"].Value);
        }
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Projects.Steps;
            namespace Projects;

            public sealed record InvalidName;

            [Step]
            internal readonly partial record struct Rename(Project Project, string Name)
            {
                private Result<Project> Execute(ProjectStore store)
                {
                    if (string.IsNullOrWhiteSpace(Name))
                    {
                        return Error(new InvalidName());
                    }

                    store.Current = Project with { Name = Name };
                    return Ok(store.Current);
                }
            }

            {{Snippet(chapter, "[Step]", "record RenameProject")}}
            """,
            "Rename.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(ChapterBlock().Matches(chapter).Count, files.Count + 1);
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static void AddTutorialSources(CompilationTest test, string chapter, bool omitCheck = false)
    {
        foreach (Match match in CodeBlock().Matches(chapter))
        {
            var file = match.Groups["file"].Value;
            if (file == "Program.cs")
            {
                continue;
            }

            var source = match.Groups["code"].Value;
            if (omitCheck && file == "RenameProject.cs")
            {
                source = source.Replace("           where CanWrite(project)\n", "", StringComparison.Ordinal);
            }

            test.Add(source, file);
        }
    }

    private static async Task<string> CompileAndRunAsync(
        Dictionary<string, string> files,
        bool withResilience = false,
        bool withTesting = false)
    {
        var test = new CompilationTest(
            ImplicitUsings,
            outputKind: OutputKind.ConsoleApplication,
            withResilience: withResilience);
        AddDependencyInjection(test);
        test.AddReference(
            MetadataReference.CreateFromFile(typeof(System.Diagnostics.ActivitySource).Assembly.Location));
        if (withTesting)
        {
            test.AddReference(MetadataReference.CreateFromFile(typeof(Foam.Testing.CallLog).Assembly.Location));
        }

        foreach (var (path, source) in files)
        {
            test.Add(source, path);
        }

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

    private static string Read(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "docs", name + ".md")).ReplaceLineEndings("\n");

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

    [GeneratedRegex(@"^\| (FOAM\d{3}) \|", RegexOptions.Multiline)]
    private static partial Regex CatalogRow();

    [GeneratedRegex(@"^```csharp\n(?<code>private IStep<.*?)\n^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex MethodBlock();

    [GeneratedRegex(
        @"^```csharp\n// (?<file>\w+\.cs)\n(?<code>.*?)\n^```$",
        RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex CodeBlock();
}
