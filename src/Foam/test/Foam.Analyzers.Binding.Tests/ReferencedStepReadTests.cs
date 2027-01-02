namespace Foam.Analyzers.Tests;

public sealed class ReferencedStepReadTests
{
    [Theory]
    [InlineData("Stored", "FOAM401")]
    [InlineData("Box.Step", "FOAM401")]
    [InlineData("Items[0]", "FOAM401")]
    [InlineData("from n in Ok(0) let box = Box from value in box.Step select value", "FOAM401")]
    [InlineData("new Pass(Ok(0).Then(_ => Stored))", "FOAM401")]
    [InlineData("Ok(0).Do(_ => Stored.Map(value => new Unit()))", "FOAM401")]
    [InlineData("ForEach(Items, item => item).Map(values => values[0])", "FOAM401")]
    [InlineData("WhenAll(Stored, Ok(0)).Map(items => items.Item1)", "FOAM401")]
    public async Task Generate_Should_CheckAStoredStep_When_ItComesFromAReference(string body, string expected)
    {
        // arrange
        var source = Composition(body);
        var generated = Library(generated: true, "[Requires<May>]").EmitReference(metadataOnly: true);
        var handwritten = Library(generated: false, "[Requires<May>]");
        var unguarded = Library(generated: false, "").EmitReference(metadataOnly: true);

        // act
        var generatedRun = new CompilationTest(source, reference: generated).Run();
        var generatedIssues = await generatedRun.AnalyzeAsync();
        var sourceIssues = await new CompilationTest(source, reference: handwritten.Output.ToMetadataReference())
            .Run()
            .AnalyzeAsync();
        var metadataIssues = await new CompilationTest(source, reference: handwritten.EmitReference(metadataOnly: true))
            .Run()
            .AnalyzeAsync();
        var unguardedRun = new CompilationTest(source, reference: unguarded).Run();

        // assert
        Assert.Contains(generatedIssues, issue => issue.Id == expected);
        Assert.Contains(sourceIssues, issue => issue.Id == expected);
        Assert.Contains(metadataIssues, issue => issue.Id == expected);
        unguardedRun.AssertValid();
        Assert.Empty(await unguardedRun.AnalyzeAsync());
    }

    [Theory]
    [InlineData("[Requires<May>]", "")]
    [InlineData("", "[Requires<May>]")]
    public async Task Analyze_Should_CheckTheStep_When_AReferencedStepIsRunThroughTheExecutor(
        string inputAttribute,
        string typeAttribute)
    {
        // arrange
        const string source = """
            using System.Threading.Tasks;
            using Foam;
            using static Lib.Group;

            public static class Runner
            {
                public static async Task<int> RunAsync()
                    => (await new StepExecutor().ExecuteAsync(new Work(7, 0))).Value;
            }
            """;
        var generated = Library(generated: true, inputAttribute, typeAttribute).EmitReference(metadataOnly: true);
        var handwritten = Library(generated: false, inputAttribute, typeAttribute);
        var unguarded = Library(generated: false, "").EmitReference(metadataOnly: true);

        // act
        var generatedRun = new CompilationTest(source, reference: generated).Run();
        var generatedIssues = await generatedRun.AnalyzeAsync();
        var sourceIssues = await new CompilationTest(source, reference: handwritten.Output.ToMetadataReference())
            .Run()
            .AnalyzeAsync();
        var metadataIssues = await new CompilationTest(source, reference: handwritten.EmitReference(metadataOnly: true))
            .Run()
            .AnalyzeAsync();
        var unguardedRun = new CompilationTest(source, reference: unguarded).Run();

        // assert
        Assert.Equal("FOAM410", Assert.Single(generatedIssues).Id);
        Assert.Equal("FOAM410", Assert.Single(sourceIssues).Id);
        Assert.Equal("FOAM410", Assert.Single(metadataIssues).Id);
        unguardedRun.AssertValid();
        Assert.Empty(await unguardedRun.AnalyzeAsync());
    }

    [Theory]
    [InlineData("internal", "[Requires<May>]", "", "", "FOAM205")]
    [InlineData("private", "[Requires<May>]", "", "", "FOAM205")]
    [InlineData("public", "", "[Requires<May>]", "", "FOAM401")]
    [InlineData(
        "public",
        "[Requires<May>]",
        "",
        "public void Deconstruct(out int n, out int tag) => (n, tag) = (N, Tag);",
        "FOAM401")]
    public async Task Generate_Should_RejectAStoredStep_When_ItsRequirementCannotBeVerified(
        string accessibility,
        string inputAttribute,
        string typeAttribute,
        string member,
        string expected)
    {
        // arrange
        var source = Composition("Stored");
        var handwritten = Library(generated: false, inputAttribute, typeAttribute, accessibility, member);

        // act
        var sourceIssues = await new CompilationTest(source, reference: handwritten.Output.ToMetadataReference())
            .Run()
            .AnalyzeAsync();
        var metadataIssues = await new CompilationTest(source, reference: handwritten.EmitReference(metadataOnly: true))
            .Run()
            .AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(sourceIssues).Id);
        Assert.Equal(expected, Assert.Single(metadataIssues).Id);
    }

    [Theory]
    [InlineData(false, "new Work(7)", "FOAM403")]
    [InlineData(false, "Stored", "FOAM401")]
    [InlineData(true, "new Work(7)", "FOAM403")]
    [InlineData(true, "Stored", "FOAM401")]
    public async Task Link_Should_CheckAReferencedTopLevelStep_When_ItDeclaresItsOwnDeconstruct(
        bool sourceReference,
        string body,
        string expected)
    {
        // arrange
        var library = new CompilationTest("""
            using Foam;
            namespace Lib;

            public sealed class May;

            [Step] public readonly partial record struct Work([Requires<May>] int Value)
            {
                public void Deconstruct(out int value) => value = Value;
                private int Execute() => Value;
            }
            """, "Library").Run();
        var reference = sourceReference
            ? library.Output.ToMetadataReference()
            : library.EmitReference(metadataOnly: true);
        var source = $$"""
            using Foam;
            using Lib;
            namespace App;

            [Step] public sealed partial record Run(Work Stored)
            {
                private IStep<int> Execute() => {{body}};
            }
            """;

        // act
        var run = new CompilationTest(source, reference: reference).Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(issues).Id);
    }

    private static string Composition(string body)
        => $$"""
            using Foam;
            using static Lib.Group;
            using static Foam.Flow;

            namespace App;

            public sealed record Container(Work Step);

            [Step] public sealed partial record Run(Work Stored, Container Box, Work[] Items)
            {
                private IStep<int> Execute() => {{body}};
            }

            [Step] public sealed partial record Pass(IStep<int> Child)
            {
                private IStep<int> Execute() => Child;
            }
            """;

    private static RunResult Library(
        bool generated,
        string inputAttribute,
        string typeAttribute = "",
        string accessibility = "public",
        string member = "")
    {
        var execute = generated
            ? "private int Execute() => N;"
            : """
                private static readonly Plan<Work, int> s_plan = new(
                    PlanNode.LeafAsync<Work, int>(static (ref step, _) => new(Ok(step.N)), CallContract.Empty, []));

                IPlan<int> IStep<int>.Plan => s_plan;
                """;
        return new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Lib;

            public static partial class Group
            {
                {{accessibility}} sealed class May;
                {{typeAttribute}}
                {{(generated ? "[Step]" : "[StepContract]")}}
                public readonly {{(generated ? "partial " : "")}}record struct Work({{inputAttribute}} int N, int Tag)
                    {{(generated ? "" : ": IStep<int>")}}
                {
                    {{member}}
                    {{execute}}
                }
            }
            """,
            "Library",
            withImplementationOutput: true).Run();
    }
}
