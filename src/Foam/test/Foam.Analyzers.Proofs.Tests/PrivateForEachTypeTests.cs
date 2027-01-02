using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateForEachTypeTests
{
    private const string Steps = """
        using System.Collections.Immutable;
        using Foam;
        using static Foam.Flow;
        namespace App;

        public static partial class G
        {
            private sealed class May;

            [Step] public sealed partial record TagFrom<T>(T Witness, [Proves(nameof(T))] int Value)
            {
                private void Execute() { }
            }

            [Step] public sealed partial record Save([Requires<May>] int Value)
            {
                private int Execute() => Value;
            }
        }

        """;

    [Theory]
    [InlineData("ForEach(new[] { new May() }, w => G.TagFrom(w, Value).Then(_ => G.Save(Value))).Map(a => a[0])")]
    [InlineData(
        "ParallelForEach(new[] { new May() }, w => G.TagFrom(w, Value).Then(_ => G.Save(Value))).Map(a => a[0])")]
    [InlineData("ForEach(new[] { new May() }, w => G.TagFrom<May>(w, Value).Then(_ => G.Save(Value))).Map(a => a[0])")]
    [InlineData(
        "ForEach(new[] { new May() }, w => ParallelForEach(new[] { w }, x => G.TagFrom(x, Value)"
            + ".Then(_ => G.Save(Value))).Map(a => a[0])).Map(a => a[0])")]
    [InlineData(
        "ParallelForEach(new[] { new May() }, w => ForEach(new[] { new May() }, _ => G.TagFrom(w, Value)"
            + ".Then(__ => G.Save(Value))).Map(a => a[0])).Map(a => a[0])")]
    public async Task Run_Should_VerifyTheCondition_When_TheLoopInfersThePrivateWitnessType(string body)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + $$"""
                public static partial class G
                {
                    [Step] public sealed partial record Run(int Value)
                    {
                        private IStep<int> Execute() => {{body}};
                    }
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await AuthoredResult.AssertSameAsync<int>(run.Output, "App.G+Run", 7);
    }

    [Theory]
    [InlineData("", "", "ForEach")]
    [InlineData("public static partial class Other {", "}", "ParallelForEach")]
    public void Generate_Should_RejectTheProof_When_TheLoopIsOutsideTheDeclaringGroup(
        string prefix,
        string suffix,
        string loop)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + $$"""
                {{prefix}}
                internal sealed class May;
                [Step] internal sealed partial record Run(int Value)
                {
                    private IStep<int> Execute() => {{loop}}(
                        new[] { new May() }, w => G.TagFrom(w, Value).Then(_ => G.Save(Value))).Map(a => a[0]);
                }
                {{suffix}}
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Contains(run.GeneratorDiagnostics, static diagnostic => diagnostic.Id == "FOAM401");
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error
                && diagnostic.Location.SourceTree?.FilePath.EndsWith(".g.cs") == true);
    }

    [Theory]
    [InlineData("ForEach")]
    [InlineData("ParallelForEach")]
    public void Generate_Should_RejectThePrivateType_When_TheLoopReturnsItFromTheGroup(string loop)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + $$"""
                public static partial class G
                {
                    [Step] public sealed partial record Run
                    {
                        private IStep<ImmutableArray<May>> Execute()
                            => {{loop}}(new[] { new May() }, w => Ok(w));
                    }
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error
                && diagnostic.Location.SourceTree?.FilePath.EndsWith(".g.cs") == true);
    }
}
