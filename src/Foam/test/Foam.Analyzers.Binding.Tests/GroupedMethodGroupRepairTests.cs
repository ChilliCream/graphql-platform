using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GroupedMethodGroupRepairTests
{
    [Theory]
    [InlineData(false, "DocumentId", "documentId", false)]
    [InlineData(true, "DocumentId", "documentId", false)]
    [InlineData(true, "Event", "@event", false)]
    [InlineData(false, "DocumentId", "documentId1", true)]
    public async Task Report_Should_OfferACompilableLambda_When_AMemberHidesAnImportedGroupedFactory(
        bool referenced,
        string input,
        string parameter,
        bool nested)
    {
        // arrange
        var library = $$"""
            using Foam;
            namespace Archive;
            public sealed record Denied;
            public static partial class Docs
            {
                [Step] public sealed partial record Load(int {{input}})
                {
                    private Result<int> Execute() => {{input}} > 0 ? Flow.Ok({{input}}) : Flow.Error(new Denied());
                }
            }
            """;
        var plan = nested ? "Flow.Ok(1).Then(documentId => Flow.Ok(documentId).Then(Load))" : "Flow.Ok(1).Then(Load)";
        var source = $$"""
            using Foam;
            using static Archive.DocsExtensions;
            namespace App;
            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => {{plan}};
                internal static IStep<int> Load(int id) => Flow.Ok(id);
            }
            """;
        var reference = referenced
            ? new CompilationTest(library, "Library").Run().EmitReference(metadataOnly: true)
            : null;
        var test = new CompilationTest(source, reference: reference);
        if (!referenced)
        {
            test.Add(library, "Library.cs");
        }

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync(), diagnostic => diagnostic.Id == "FOAM201");
        var suggested = Assert.Single(
            issue.GetMessage().Split('\''),
            part => part.Contains("global::Archive.Docs.Load", StringComparison.Ordinal));
        test.Replace("Steps.cs", source.Replace("Then(Load)", $"Then({suggested})", StringComparison.Ordinal));
        var repaired = test.Run(allowAuthoredErrors: true);

        // assert
        var errors = repaired
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Empty(errors);
        Assert.Empty(await repaired.AnalyzeAsync());
        var error = repaired
            .Output.GetTypeByMetadataName("App.Run+Error")
            ?.GetUnionCaseFactories()
            .Single()
            .Parameters.Single()
            .Type.ToDisplayString();
        Assert.Equal(($"{parameter} => global::Archive.Docs.Load({parameter})", "Archive.Denied"), (suggested, error));
    }
}
