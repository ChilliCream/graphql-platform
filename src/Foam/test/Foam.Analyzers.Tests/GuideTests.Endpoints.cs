namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    [Theory]
    [InlineData("FOAM605", false)]
    [InlineData("FOAM609", true)]
    public async Task EndpointGuide_Should_CompileTheRepair_When_TheFirstExampleReportsTheRule(
        string id,
        bool nativeAot)
    {
        // arrange
        var page = ReadDiagnosticPage(id);
        var snippets = ChapterBlock().Matches(page).Select(match => match.Groups["code"].Value).ToArray();
        Assert.Equal(3, snippets.Length);
        var original = new CompilationTest(snippets[0], withAspNetCore: true);
        original.Add(snippets[1], "Original.cs");
        var repaired = new CompilationTest(snippets[0], withAspNetCore: true);
        repaired.Add(snippets[2], "Repair.cs");
        var options = nativeAot ? CompilationTest.WithBuildProperty("EnableAotAnalyzer", "true") : null;

        // act
        var run = original.Run();
        var issues = await run.AnalyzeAsync(options);
        var repair = repaired.Run();
        var repairedIssues = await repair.AnalyzeAsync(options);

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(id, issue.Id);
        Assert.Contains($"\n{issue.GetMessage()}\n", page, StringComparison.Ordinal);
        repair.AssertValid();
        Assert.Empty(repairedIssues);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public async Task GuardedStepGuide_Should_ReportFOAM410_When_TheExampleDoesNotEstablishTheCondition(
        int example,
        bool guarded)
    {
        // arrange
        var snippets = ChapterBlock()
            .Matches(ReadDiagnosticPage("FOAM410"))
            .Select(match => match.Groups["code"].Value)
            .ToArray();
        Assert.Equal(10, snippets.Length);
        var test = new CompilationTest(snippets[0], withTesting: example == 5, withHotChocolate: example is 6 or 7);
        test.Add(snippets[example], "Example.cs");
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(guarded, issues.Any(static issue => issue.Id == "FOAM410"));
    }
}
