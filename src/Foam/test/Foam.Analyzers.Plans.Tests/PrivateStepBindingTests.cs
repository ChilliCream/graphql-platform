namespace Foam.Analyzers.Tests;

public sealed class PrivateStepBindingTests
{
    [Theory]
    [InlineData("string", "from projects in ListProjects() from n in Fail() select \"x\"", "FOAM311")]
    [InlineData("int", "ListProjects().OrElse(_ => Ok(new List<Project>())).Map(x => x.Count)", "FOAM309")]
    [InlineData("int", "Validate(ListProjects(), ListProjects()).Map((a, b) => a.Count)", "FOAM312")]
    [InlineData("int", "ListProjects().Retry(Schedule.On<Missing>(Schedule.Recurs(1))).Map(x => x.Count)", "FOAM313")]
    public async Task Analyze_Should_UseTheKnownErrorContract_When_AClosedReceiverUsesAnExtension(
        string value,
        string body,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Resilience;
            using static Foam.Flow;
            namespace Shop;

            public sealed class Project;
            public sealed class Missing;
            public sealed class Store { public List<Project> Projects { get; } = new(); }
            public static class Queries
            {
                public static Task<List<T>> ToListAsync<T>(this IEnumerable<T> values) => Task.FromResult(new List<T>(values));
            }

            [Step] public sealed partial record AddKey(bool Bad)
            {
                private IStep<{{value}}> Execute() => {{body}};
                private static IStep<List<Project>> ListProjects() => Step((Store db) => db.Projects.ToListAsync());
                private IStep<int> Fail() => Step(() => Bad ? Error("bad") : Ok(1));
            }
            """,
            withResilience: true);

        // act
        var diagnostics = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(diagnostics).Id);
    }
}
