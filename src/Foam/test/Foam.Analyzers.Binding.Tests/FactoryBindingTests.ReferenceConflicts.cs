namespace Foam.Analyzers.Tests;

public partial class FactoryBindingTests
{
    [Fact]
    public async Task Link_Should_UseThePublicStep_When_AnotherReferenceHasAnInternalTypeWithTheSameName()
    {
        // arrange
        var producer = new CompilationTest(
            """
            using Foam;
            namespace Shop;
            [Step] public sealed partial record Load(int Id)
            {
                private int? Execute() => Id;
            }
            [Step] public sealed partial record Hold<T>(T Value)
            {
                private T Execute() => Value;
            }
            """,
            "PublicSteps",
            withImplementationOutput: true).Run();
        var shadows = new CompilationTest(
            """
            namespace Shop;
            internal sealed record Load(string Id);
            internal sealed record Hold<T>(string Value);
            """,
            "InternalTypes").Run().EmitReference();
        var test = new CompilationTest("", reference: producer.EmitReference(), withImplementationOutput: true);
        test.Add(
            """
            using Foam;
            namespace App;
            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => new Shop.Load(Id)
                    .Then(value => Shop.Steps.Hold(value))
                    .Map(value => value ?? -1);
            }
            """,
            "Read.cs");
        var withoutShadows = test.Run();

        // act
        test.AddReference(shadows);
        var run = test.RunFresh();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(2, run.Input.GetTypesByMetadataName("Shop.Load").Length);
        Assert.Equal(2, run.Input.GetTypesByMetadataName("Shop.Hold`1").Length);
        Assert.Equal("PublicSteps", GetBoundConstructor(run).Constructor.ContainingAssembly.Name);
        Assert.Equal("PublicSteps", GetBoundMethod(run, "Hold").ContainingAssembly.Name);
        withoutShadows.AssertValid();
        run.AssertValid();
        Assert.Empty(diagnostics);
        Assert.Equal(ReadSources(withoutShadows), ReadSources(run));
        Assert.Equal(42, (await RunImportedConstructorAsync(producer, run)).Value);

        static IEnumerable<(string HintName, string Source)> ReadSources(RunResult result)
            => result
                .Result.GeneratedSources.OrderBy(static source => source.HintName, StringComparer.Ordinal)
                .Select(static source => (source.HintName, source.SourceText.ToString()));
    }
}
