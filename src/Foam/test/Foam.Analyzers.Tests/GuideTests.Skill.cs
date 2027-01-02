using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    private const string SkillPage = "SKILL";
    private const string ProgramFile = "Program.cs";
    private const string ImplicitUsingsFile = "ImplicitUsings.cs";
    private const int MaxSkillPageLines = 200;

    private static readonly string s_skillFolder = Path.Combine(FindFoamRoot(), "src", "Foam", "skill");

    public static TheoryData<string> SkillPages { get; } =
    [
        SkillPage,
        "composition",
        "conditions",
        "diagnostics",
        "endpoints",
        "hotchocolate",
        "mocha",
        "observing",
        "recovery",
        "refactoring",
        "resources",
        "running",
        "testing",
        "wrappers"
    ];

    // A page with a program is run. No list names these pages, so a new program cannot stay unchecked.
    public static TheoryData<string> SkillProgramPages => [.. SkillPages.Select(row => row.Data).Where(HasProgram)];

    [Fact]
    public void Skill_Should_StayWithinTheLineLimit_When_APageGrows()
    {
        // act
        var pages = Directory
            .EnumerateFiles(s_skillFolder, "*.md")
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path), path => File.ReadLines(path).Count());

        // assert
        Assert.Equal(SkillPages.Select(row => row.Data), pages.Keys.Order(StringComparer.Ordinal));
        Assert.All(pages, page => Assert.InRange(page.Value, 1, MaxSkillPageLines));
    }

    [Theory]
    [MemberData(nameof(SkillPages))]
    public void Skill_Should_UseOnlyCheckedFences_When_APageHasABlock(string page)
    {
        // arrange
        var markdown = ReadSkillPage(page);

        // act
        var fences = Fence().Matches(markdown).Select(match => match.Value).ToArray();
        var openings = fences.Where((_, index) => index % 2 == 0).ToArray();
        var closings = fences.Where((_, index) => index % 2 == 1).ToArray();

        // assert
        // The tests compile the csharp blocks and compare the text block with the output of the program.
        // A block behind any other fence, such as ~~~ or a fence without a language, would stay unchecked.
        Assert.All(openings, fence => Assert.Contains(fence, new[] { "```csharp", "```text" }));
        Assert.All(closings, fence => Assert.Equal("```", fence));
        Assert.Equal(openings.Length, closings.Length);
        Assert.Equal(openings.Count(fence => fence == "```csharp"), ChapterBlock().Count(markdown));
        Assert.Equal(HasProgram(page) ? 1 : 0, OutputBlock().Count(markdown));
        Assert.Equal(openings.Count(fence => fence == "```text"), OutputBlock().Count(markdown));
    }

    [Theory]
    [MemberData(nameof(SkillPages))]
    public void Skill_Should_LinkOnlyToPackagedFiles_When_APageNamesAnotherPage(string page)
    {
        // arrange
        var files = PackagedDocs();

        // act
        var broken = SkillLink()
            .Matches(ChapterBlock().Replace(ReadSkillPage(page), ""))
            .Select(match => match.Groups["path"].Value)
            .Where(path => !path.StartsWith("http", StringComparison.Ordinal))
            .Where(path =>
            {
                var name = path.Split('#')[0];
                var target = Path.GetFullPath(Path.Combine("/docs/agents", name.Length == 0 ? page + ".md" : name));
                return !files.TryGetValue(target, out var file)
                    || (path.Split('#') is [_, var anchor] && !HasHeading(file, anchor));
            });

        // assert
        Assert.Empty(broken);
    }

    [Theory]
    [MemberData(nameof(SkillPages))]
    public async Task Skill_Should_CompileWithoutADiagnostic_When_UsingEveryCorrectBlock(string page)
    {
        // arrange
        var test = SkillCompilation(page, SkillFiles(page));

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(issues);
        run.AssertValid();
    }

    [Theory]
    [MemberData(nameof(SkillPages))]
    public async Task Skill_Should_ReportExactlyTheNamedDiagnostics_When_BlocksAreMarkedWrong(string page)
    {
        // arrange
        var files = SkillFiles(page);
        files.Remove(ProgramFile);
        var expected = new List<(string Path, int Line, string Id)>();
        foreach (var (index, block) in SkillBlocks(page).Where(IsWrong).Index())
        {
            var path = $"Wrong{index}.cs";
            files.Add(path, block);
            foreach (var (line, text) in block.Split('\n').Index())
            {
                // One mistake can report two ids: "// Wrong: FOAM221 and CS0029."
                foreach (var id in WrongMarker().Match(text).Groups["id"].Captures.Select(capture => capture.Value))
                {
                    expected.Add((path, line, id));
                }
            }
        }

        // act
        var run = SkillCompilation(page, files).Run(allowAuthoredErrors: expected.Count > 0);
        var issues = await run.AnalyzeAsync();

        // assert
        // The warnings and errors of the compiler count too, wherever they are: a block must name every id it causes.
        var compiler = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(issue => issue.Severity >= DiagnosticSeverity.Warning);
        var all = issues.Concat(compiler).ToArray();
        var reported = all.Select(issue =>
            {
                var location = issue.Location.GetMappedLineSpan();
                var marker = expected.LastOrDefault(marker =>
                    marker.Path == location.Path && marker.Line <= location.StartLinePosition.Line
                );
                return (location.Path, marker.Line, issue.Id);
            })
            .Order()
            .ToArray();

        // The message lists every diagnostic, so that a page can be corrected from one run.
        Assert.True(
            expected.Order().SequenceEqual(reported),
            $"Expected: {string.Join(", ", expected)}\nReported: {string.Join(", ", reported)}\n{string.Join('\n', all.Select(issue => issue.ToString()))}");
    }

    [Theory]
    [MemberData(nameof(SkillProgramPages))]
    public async Task Skill_Should_PrintTheDocumentedOutput_When_RunningTheProgramOfAPage(string page)
    {
        // arrange
        var expected = Assert.Single(OutputBlock().Matches(ReadSkillPage(page))).Groups["text"].Value;

        // act
        var output = await CompileAndRunAsync(SkillFiles(page), withResilience: true);

        // assert
        // A failed comparison shows only the first difference. The log holds the whole output.
        TestContext.Current.TestOutputHelper?.WriteLine(output);
        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task Skill_Should_PassEveryTest_When_RunningTheTestsOfTheTestingPage()
    {
        // arrange
        const string page = "testing";

        // act
        var passed = await RunTestsAsync(SkillCompilation(page, SkillFiles(page)));

        // assert
        Assert.Equal(TestMarker().Count(ReadSkillPage(page)), passed);
        Assert.NotEqual(0, passed);
    }

    // The Markdown files of the package by their path in it, as Foam.csproj packs them.
    private static Dictionary<string, string> PackagedDocs()
    {
        var files = new Dictionary<string, string> { ["/docs/llms.txt"] = Path.Combine(s_skillFolder, "..", "llms.txt") };
        Add(s_guideFolder, "/docs");
        Add(Path.Combine(s_repositoryRoot, "docs", "foam"), "/docs");
        Add(s_skillFolder, "/docs/agents");
        return files;

        void Add(string folder, string target)
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories))
            {
                files.Add(Path.GetFullPath(Path.Combine(target, Path.GetRelativePath(folder, file))), file);
            }
        }
    }

    private static CompilationTest SkillCompilation(string page, Dictionary<string, string> files)
    {
        var withHotChocolate = page == "hotchocolate";
        var test = new CompilationTest(
            ImplicitUsings,
            outputKind: files.ContainsKey(ProgramFile)
                ? OutputKind.ConsoleApplication
                : OutputKind.DynamicallyLinkedLibrary,
            withResilience: true,
            withMocha: true,
            withHotChocolate: withHotChocolate,
            withImplementationOutput: withHotChocolate,
            withAspNetCore: page == "endpoints");
        if (withHotChocolate)
        {
            var folder = Path.Combine(FindFoamRoot(), "examples", "HotChocolate");
            var models = Directory.EnumerateFiles(Path.Combine(folder, "Model"), "*.cs");
            var steps = Directory.EnumerateFiles(Path.Combine(folder, "Steps"), "*.cs");
            foreach (var file in models.Concat(steps))
            {
                test.Add(File.ReadAllText(file), file);
            }
        }

        AddDependencyInjection(test);
        foreach (var type in new[] { typeof(System.Diagnostics.ActivitySource), typeof(Assert), typeof(FactAttribute) })
        {
            test.AddReference(MetadataReference.CreateFromFile(type.Assembly.Location));
        }

        // xUnit is built for .NET Standard.
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        test.AddReference(MetadataReference.CreateFromFile(Path.Combine(runtime, "netstandard.dll")));

        foreach (var (path, code) in files)
        {
            test.Add(code, path);
        }

        return test;
    }

    // The correct blocks of a page form one project. A page without its own Foam import continues the project of SKILL.md.
    private static Dictionary<string, string> SkillFiles(string page)
    {
        // The pages assume the implicit usings of a console project, which include these two.
        var files = new Dictionary<string, string>
        {
            [ImplicitUsingsFile] = "global using System.IO;\nglobal using System.Linq;\n"
        };
        var blocks = SkillBlocks(page).Where(block => !IsWrong(block)).ToArray();
        if (!blocks.Any(block => block.Contains("global using Foam;", StringComparison.Ordinal)))
        {
            files = SkillFiles(SkillPage);
            files.Remove(ProgramFile);
        }

        foreach (var (index, block) in blocks.Index())
        {
            files.Add(IsProgram(block) ? ProgramFile : $"{page}{index}.cs", block);
        }

        return files;
    }

    private static bool HasProgram(string page)
        => ChapterBlock().Matches(ReadSkillPage(page)).Any(match => IsProgram(match.Groups["code"].Value));

    private static bool IsProgram(string block) => block.StartsWith($"// {ProgramFile}\n", StringComparison.Ordinal);

    private static string[] SkillBlocks(string page)
    {
        var markdown = ReadSkillPage(page);
        var blocks = ChapterBlock().Matches(markdown).Select(match => match.Groups["code"].Value).ToArray();

        // A code fence that the pattern cannot read would stay unchecked.
        Assert.Equal(CodeFence().Count(markdown), blocks.Length);
        return blocks;
    }

    private static bool IsWrong(string block) => WrongMarker().IsMatch(block);

    private static string ReadSkillPage(string page)
        => File.ReadAllText(Path.Combine(s_skillFolder, page + ".md")).ReplaceLineEndings("\n");

    // The anchor of a heading as GitHub and the docs site build it.
    private static bool HasHeading(string file, string anchor)
        => File.ReadLines(file)
            .Where(line => line.StartsWith('#'))
            .Select(line => line.TrimStart('#').Trim().ToLowerInvariant())
            .Select(heading => string.Concat(heading.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')))
            .Any(heading => heading.Replace(' ', '-') == anchor);

    [GeneratedRegex(
        @"^ *// Wrong: (?<id>(FOAM\d{3}|CS\d{4}))( and (?<id>(FOAM\d{3}|CS\d{4})))*\b",
        RegexOptions.Multiline)]
    private static partial Regex WrongMarker();

    [GeneratedRegex(@"^\s*```c", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex CodeFence();

    [GeneratedRegex(@"^[ \t]*(```|~~~).*$", RegexOptions.Multiline)]
    private static partial Regex Fence();

    [GeneratedRegex(@"\]\((?<path>[^)\s]+)\)")]
    private static partial Regex SkillLink();
}
