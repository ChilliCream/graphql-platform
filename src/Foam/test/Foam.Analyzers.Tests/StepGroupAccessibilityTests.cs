namespace Foam.Analyzers.Tests;

public sealed class StepGroupAccessibilityTests
{
    private const string Header = """
        using Foam;
        using static Foam.Flow;
        namespace Shop;

        """;

    private const string Step = """
        [Step] public sealed partial record Find(int Id)
        {
            private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new NotFound());
        }
        """;

    [Theory]
    [InlineData("internal sealed record NotFound;", "", false)]
    [InlineData("", "internal sealed record NotFound;", false)]
    [InlineData("public sealed record NotFound;", "", false)]
    [InlineData("", "internal sealed record NotFound;", true)]
    public async Task Generate_Should_AcceptTheErrorType_When_TheGroupMakesTheStepInternal(
        string inside,
        string beside,
        bool nested)
    {
        // arrange
        var members = $"{inside}\n{Step}";
        if (nested)
        {
            members = $"public static partial class Reads {{ {members} }}";
        }
        var test = new CompilationTest(
            Header
                + $$"""
                {{beside}}
                internal static partial class Clients
                {
                    {{members}}
                }
                """,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var step = nested ? "Shop.Clients+Reads+Find" : "Shop.Clients+Find";
        Assert.NotNull(run.Output.GetTypeByMetadataName(step + "+Error"));
    }

    [Fact]
    public void Generate_Should_RejectAnInternalErrorType_When_TheStepAndItsGroupArePublic()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                public static partial class Clients
                {
                    internal sealed record NotFound;
                    {{Step}}
                }
                """,
            withImplementationOutput: true);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal("Shop.Clients.Find", issue.Properties["foam.step"]);
    }
}
