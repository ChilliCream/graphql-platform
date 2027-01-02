using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public sealed class HandwrittenWrapperFactoryTests
{
    private const string Wrapper = """
        using Foam;

        namespace Library;

        [StepContract([])]
        public readonly record struct Wrapper(IStep<int> Child) : IStep<int>
        {
            private static readonly Plan<Wrapper, int> s_plan = new(
                PlanNode.LeafAsync<Wrapper, int>(
                    static (ref step, context) => step.Execute(context),
                    CallContract.Empty,
                    []));

            IPlan<int> IStep<int>.Plan => s_plan;

            private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context)
                => Child.RunAsync(context);

            public static Wrapper Create(IStep<int> child) => new(child);
        }

        public static class Steps
        {
            [StepFactory]
            public static Wrapper Wrapper(IStep<int> child) => new(child);
        }
        """;

    [Theory]
    [InlineData("Library.Wrapper.Create(Flow.Ok(1))", true, "FOAM212")]
    [InlineData("Library.Steps.Wrapper(Flow.Ok(1))", false, "FOAM210")]
    public async Task Link_Should_RejectHandwrittenFactories_When_TheyAreOutsideTheRecognizedFactoryPath(
        string expression,
        bool import,
        string expected)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Run
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;
        CompilationTest test;
        if (import)
        {
            var producer = new CompilationTest(Wrapper, "Library").Run();
            producer.AssertValid();
            test = new CompilationTest(source, reference: producer.EmitReference(metadataOnly: true));
        }
        else
        {
            test = new CompilationTest(source);
            test.Add(Wrapper, "Wrapper.cs");
        }

        // act
        var result = test.Run();
        var diagnostics = await result.AnalyzeAsync();

        // assert
        Assert.Equal(
            import ? [expected] : ["FOAM206", expected],
            diagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal));
        var diagnostic = Assert.Single(diagnostics, issue => issue.Id == expected);
        var location = diagnostic.Location.GetMappedLineSpan();
        Assert.Equal("Steps.cs", location.Path);
        Assert.Equal(new LinePosition(5, 36), location.StartLinePosition);
    }
}
