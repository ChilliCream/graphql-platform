using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public sealed class AnalyzerOwnershipTests
{
    [Fact]
    public void SupportedDiagnostics_Should_HaveOnlyExpectedOwners_When_FoamAnalyzersAreDiscovered()
    {
        // arrange
        var analyzerTypes = typeof(FoamGenerator).Assembly.GetTypes()
            .Where(type => typeof(DiagnosticAnalyzer).IsAssignableFrom(type)
            && type.IsDefined(typeof(DiagnosticAnalyzerAttribute), inherit: false));

        // act
        var owners = FoamAnalyzerSet.All.SelectMany(analyzer => analyzer.SupportedDiagnostics
            .Select(descriptor => (descriptor.Id, Owner: analyzer.GetType()))).ToLookup(static entry => entry.Id);

        // assert
        Assert.Equal(analyzerTypes.OrderBy(static type => type.Name),
            FoamAnalyzerSet.All.Select(static analyzer => analyzer.GetType()).OrderBy(static type => type.Name));
        Assert.All(owners.Where(static owner => owner.Key != "FOAM231"), owner => Assert.Single(owner));
        Assert.Equal(
            [typeof(Analyzers.FactoryBindingAnalyzer), typeof(Analyzers.StepUsageAnalyzer)],
            owners["FOAM231"].Select(static owner => owner.Owner).OrderBy(static owner => owner.Name));
        Assert.DoesNotContain("FOAM101", owners.Select(static group => group.Key));
        Assert.DoesNotContain("FOAM201", owners.Select(static group => group.Key));
        Assert.Empty(owners["FOAM411"]);
    }

    [Theory]
    [InlineData("Read.g.cs", "")]
    [InlineData("Read.cs", "[System.CodeDom.Compiler.GeneratedCode(\"Fixture\", \"1\")] ")]
    public async Task Analyze_Should_RequireRelease_When_UsingIsInAnAuthoredGeneratedMethod(string path, string attribute)
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            [Step] public partial record Open
            {
                private Result<int> Execute() => Flow.Ok(1);
            }
            """);
        test.Add($$"""
            using Foam;
            [Step] public partial record Read
            {
                {{attribute}}private IStep<int> Execute() => Flow.Using(new Open(), id => Flow.Ok(id));
            }
            """, path);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM504", issue.Id);
        Assert.Equal(path, issue.Location.SourceTree!.FilePath);
        Assert.Equal(
            "new Open()",
            issue
                .Location.SourceTree.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }
}
