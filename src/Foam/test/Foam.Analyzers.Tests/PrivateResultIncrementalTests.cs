using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateResultIncrementalTests
{
    [Fact]
    public async Task Generate_Should_RefreshOnlyTheChangedContract_When_AResultMethodIsInAnotherFile()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => Find();
            }
            """,
            withImplementationOutput: true);
        const string helper = """
            using Foam;
            using static Foam.Flow;

            public sealed record Missing;
            public sealed record Archived;
            public sealed partial record Read
            {
                private static Result<int> Find() => Error(new Missing());
            }
            """;
        test.Add(helper, "Find.cs");
        test.Add("public sealed record Unrelated(int Id);", "Unrelated.cs");
        var before = test.Run();

        // act
        test.Replace("Find.cs", helper.Replace("new Missing()", "new Archived()", StringComparison.Ordinal));
        var changed = test.Run();
        test.Replace("Unrelated.cs", "public sealed record Unrelated(string Name);");
        var unrelated = test.Run();

        // assert
        Assert.Equal(["Missing"], ReadErrors(before));
        changed.AssertValid();
        Assert.Empty(await unrelated.AnalyzeAsync());
        Assert.Equal(["Archived"], ReadErrors(changed));
        Assert.Equal(1, unrelated.Count("Foam.Steps.Files", IncrementalStepRunReason.Cached));
        Assert.Equal(1, unrelated.Count("Foam.PlanFile", IncrementalStepRunReason.Cached));
    }

    private static string[] ReadErrors(RunResult run)
        => run.Output.GetTypeByMetadataName("Read+Error")
            ?.GetUnionCaseFactories()
            .SelectMany(static factory => factory.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString())
            .ToArray()
        ?? [];
}
