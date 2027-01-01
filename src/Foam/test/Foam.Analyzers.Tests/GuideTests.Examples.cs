using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    private static readonly string s_repositoryRoot = Path.GetFullPath(Path.Combine(FindFoamRoot(), "..", ".."));

    private static readonly string s_guideFolder = Path.Combine(s_repositoryRoot, "website", "content", "docs", "foam");

    /// <summary>
    /// Gets every C# block of the guides, by page and position. No list names them, so a new one cannot stay unchecked.
    /// </summary>
    public static TheoryData<string, int> GuideExamples
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (var page in GuidePages())
            {
                foreach (var (index, example) in GuideExample.ReadAll(Read(page)).Index())
                {
                    if (!GuideProject.HasNoCode(example.Code))
                    {
                        data.Add(page, index);
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(GuideExamples))]
    public async Task Guide_Should_ReportOnlyTheNamedDiagnostics_When_CompilingAnExample(string page, int index)
    {
        // arrange
        var examples = GuideExample.ReadAll(Read(page));
        var example = examples[index];
        var test =
            page == "diagnostics/foam401" && example.Code.Contains("record RenameStored(", StringComparison.Ordinal)
                ? new CompilationTest(example.Code, "App", CreateGuideProject(page).Compile().Run().EmitReference())
            : GuideProject.IsStandalone(example.Code) ? GuideProject.CompileStandalone(example.Code)
            : CreateGuideProject(page)
                // Code outside of a tab belongs to both styles. One of them is enough to compile it.
                .AddDeclarations(examples.Take(index), example.Syntax.Length == 0 ? "Linq" : example.Syntax)
                .AddExample(example.Code)
                .Compile();

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();
        var compiler = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(issue => issue.Severity >= DiagnosticSeverity.Warning)
            .ToArray();

        // assert
        var isExpected = issues.Select(issue => issue.Id).Distinct().Order(StringComparer.Ordinal).SequenceEqual(example.Ids)
            // An example that shows a mistake can also cause errors of the compiler.
            && (example.Ids.Length > 0 || compiler.Length == 0)
            && MarkedLines(run.Input).All(marker => issues.Any(issue => issue.Id == marker.Id && IsAt(issue, marker)));
        Assert.True(
            isExpected,
            $"{page}.md({example.Line}) {example.Syntax}: expected [{string.Join(", ", example.Ids)}]\n"
            + $"{string.Join('\n', issues.Concat(compiler).Select(issue => issue.ToString()))}\n{example.Code}");
    }

    [Fact]
    public async Task UncheckedResultPage_Should_QuoteTheError_When_TheAccessCheckIsMissing()
    {
        // arrange
        const string page = "diagnostics/foam411";
        var source = Example(page, "", "record GetProject(")
            .Replace("           where Projects.CheckAccess(project)\n", "", StringComparison.Ordinal);

        // act
        var issues = await new CompilationTest(source).Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM411", issue.Id);
        Assert.Equal(DocumentedMessage(page), issue.GetMessage());
    }

    // The Hot Chocolate guide and the other diagnostics have complete files, which tests of their own compile.
    private static IEnumerable<string> GuidePages()
        => Directory
            .EnumerateFiles(s_guideFolder, "*.md", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(s_guideFolder, path)[..^".md".Length].Replace('\\', '/'))
            .Where(page => page != "hot-chocolate")
            .Where(page =>
                !page.StartsWith("diagnostics/", StringComparison.Ordinal)
                || page is "diagnostics/foam401" or "diagnostics/foam411"
            )
            .Order(StringComparer.Ordinal);

    private static GuideProject CreateGuideProject(string page)
        => page == "diagnostics/foam401"
            ? new GuideProject(
                "ProjectTracker",
                "global using static ProjectTracker.OperatorsExtensions;",
                false,
                GuideModel.ProjectTypes,
                GuideModel.Projects,
                GuideModel.Resources,
                GuideModel.MissingCondition)
            : new GuideProject(
                "ProjectTracker",
                "global using static ProjectTracker.OperatorsExtensions;",
                page == "hosting",
                GuideModel.ProjectTypes,
                GuideModel.Projects,
                GuideModel.Errors,
                GuideModel.Resources,
                GuideModel.OtherLibraries,
                page switch
                {
                    "testing" or "diagnostics/foam411" => Example("conditions/index", "", "record ProjectTask(")
                        + "\n"
                        + Example("conditions/index", "", "interface ITaskAccess"),
                    "best-practices" => GuideModel.BestPractices,
                    "hosting" => GuideModel.Hosting,
                    _ => ""
                });

    private static GuideProject CreateGuideProject(string page, string syntax)
        => CreateGuideProject(page).AddDeclarations(GuideExample.ReadAll(Read(page)), syntax);

    private static IEnumerable<(string Path, int Line, string Id)> MarkedLines(Compilation compilation)
        => compilation
            .SyntaxTrees.SelectMany(tree => tree
                .ToString()
                .Split('\n')
                .Index()
                .Select(line => (Path: tree.FilePath, Line: line.Index, Id: GuideExample.Marker().Match(line.Item).Groups["id"].Value))
                .Where(marker => marker.Id.Length > 0));

    private static bool IsAt(Diagnostic issue, (string Path, int Line, string Id) marker)
    {
        var span = issue.Location.GetLineSpan();
        return span.Path == marker.Path && span.StartLinePosition.Line == marker.Line;
    }

    // The block of a page in one of its two styles.
    private static string Example(string page, string syntax, string contains)
        => GuideExample
            .ReadAll(Read(page))
            .First(example => example.Syntax == syntax && example.Code.Contains(contains, StringComparison.Ordinal))
            .Code;
}
