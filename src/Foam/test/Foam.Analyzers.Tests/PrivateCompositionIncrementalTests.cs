using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateCompositionIncrementalTests
{
    private const string Owner = """
        using Foam;
        namespace Shop;
        public sealed record Missing(int Id);
        public sealed record Denied(int Id);
        [Step] public sealed partial record AddKey(int Id)
        {
            private IStep<int> Execute() => Load();
        }
        """;

    private const string Method = """
        using Foam;
        namespace Shop;
        public sealed partial record AddKey
        {
            private IStep<int> Load() => Id < 0 ? Flow.Error(new Missing(Id)) : Flow.Ok(Id);
        }
        """;

    [Fact]
    public void Generate_Should_UpdateTheOwnerError_When_APrivateCompositionChangesItsError()
    {
        // arrange
        var test = new CompilationTest(Owner, withImplementationOutput: true);
        test.Add(Method, "Load.cs");
        var before = test.Run();
        test.Replace("Load.cs", Method.Replace("new Missing", "new Denied", StringComparison.Ordinal));

        // act
        var after = test.Run();

        // assert
        before.AssertValid();
        after.AssertValid();
        Assert.Equal("Missing", Error(before));
        Assert.Equal("Denied", Error(after));
    }

    [Fact]
    public void Generate_Should_ReuseAllSources_When_TheEditIsUnrelatedToThePrivateComposition()
    {
        // arrange
        var test = new CompilationTest(Owner, withImplementationOutput: true);
        test.Add(Method, "Load.cs");
        const string other = "namespace Shop; public class Utility { public int Number() => 1; }";
        test.Add(other, "Other.cs");
        var before = test.Run();
        test.Replace("Other.cs", other.Replace("=> 1;", "=> 2;", StringComparison.Ordinal));

        // act
        var after = test.Run();

        // assert
        Assert.Equal("Missing", Error(after));
        Assert.Equal(Sources(before), Sources(after));
        Assert.Equal(1, after.Count("Foam.Link", IncrementalStepRunReason.Cached));
        Assert.All(
            after
                .Result.TrackedOutputSteps.Values.SelectMany(static steps => steps)
                .SelectMany(static step => step.Outputs),
            static output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
    }

    [Fact]
    public void Generate_Should_MatchAFreshRun_When_ATypeUsedByThePrivateBodyChanges()
    {
        // arrange
        var method = Method.Replace("new Missing(Id)", "ErrorFactory.Create(Id)", StringComparison.Ordinal);
        const string other =
            "namespace Shop; public static class ErrorFactory { public static Missing Create(int id) => new(id); }";
        var changed = other.Replace("static Missing", "static Denied", StringComparison.Ordinal);
        var test = new CompilationTest(Owner, withImplementationOutput: true);
        test.Add(method, "Load.cs");
        test.Add(other, "Other.cs");
        var before = test.Run();
        test.Replace("Other.cs", changed);

        // act
        var after = test.Run();
        var expected = test.RunFresh();

        // assert
        before.AssertValid();
        after.AssertValid();
        expected.AssertValid();
        Assert.Equal("Missing", Error(before));
        Assert.Equal("Denied", Error(after));
        Assert.Equal(Sources(expected), Sources(after));
    }

    [Fact]
    public void Generate_Should_KeepTheSameSources_When_AnUncalledPrivateMethodChanges()
    {
        // arrange
        var test = new CompilationTest(
            Owner.Replace("=> Load();", "=> Flow.Ok(Id);", StringComparison.Ordinal),
            withImplementationOutput: true);
        var before = test.Run();
        test.Add(
            Method.Replace(
                "=> Id < 0 ? Flow.Error(new Missing(Id)) : Flow.Ok(Id);",
                "{ var value = Id; return Flow.Ok(value); }",
                StringComparison.Ordinal),
            "Load.cs");

        // act
        var after = test.Run();

        // assert
        after.AssertValid();
        Assert.Equal(Sources(before), Sources(after));
    }

    [Fact]
    public async Task Generate_Should_RenumberTheOwnerCalls_When_AnotherPartialFileAddsAPrivateCall()
    {
        // arrange
        const string source = """
            using System.Threading.Tasks;
            using Foam;
            namespace Shop;
            [Step] public sealed partial record Number(int Value)
            {
                private int Execute() => Value + 1;
            }
            [Step] public sealed partial record Operation
            {
                private IStep<int> Execute() => BODY;
                public static async Task<int[]> Probe()
                {
                    var runtime = new StepRuntime(Number.Replace((step, _) => new(step.Value * 10))
                        .In<Operation>(call: 3));
                    var compiled = await runtime.RunAsync(Plan, new Operation(), default);
                    var walked = await runtime.RunAsync(Plan.RewriteWithoutCompiledMethods(), new Operation(), default);
                    return [compiled.Value, walked.Value];
                }
            }
            """;
        const string method = """
            using Foam;
            namespace Shop;
            public partial record Operation { private IStep<int> Load(int x) => BODY; }
            """;
        var test = Test("new Number(1).Then(x => Load(x)).Then(x => new Number(x))");
        test.Add(method.Replace("BODY", "new Number(x)", StringComparison.Ordinal), "Load.cs");
        var before = test.Run();
        test.Replace(
            "Load.cs",
            method.Replace("BODY", "new Number(x).Then(y => new Number(y))", StringComparison.Ordinal));

        // act
        var after = test.Run();
        var inlineBefore = await Run(Test("new Number(1).Then(x => new Number(x)).Then(x => new Number(x))").Run());
        var inlineAfter = await Run(
            Test(
                    """
                    new Number(1).Then(x => new Number(x)).Then(x => new Number(x)).Then(x => new Number(x))
                    """)
                .Run());
        var actualBefore = await Run(before);
        var actualAfter = await Run(after);

        // assert
        Assert.Equal([30, 30], inlineBefore);
        Assert.Equal([31, 31], inlineAfter);
        Assert.Equal(inlineBefore, actualBefore);
        Assert.Equal(inlineAfter, actualAfter);
        Assert.Equal(Sources(test.RunFresh()), Sources(after));

        static CompilationTest Test(string body)
            => new(source.Replace("BODY", body, StringComparison.Ordinal), withImplementationOutput: true);

        static async Task<int[]> Run(RunResult run)
        {
            run.AssertValid();
            using var stream = new MemoryStream();
            var emit = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
            stream.Position = 0;
            var loader = new AssemblyLoadContext(nameof(PrivateCompositionIncrementalTests), isCollectible: true);
            try
            {
                var type = loader.LoadFromStream(stream).GetType("Shop.Operation")!;
                return await (Task<int[]>)type.GetMethod("Probe")!.Invoke(null, null)!;
            }
            finally
            {
                loader.Unload();
            }
        }
    }

    private static string? Error(RunResult run)
        => run
            .Output.GetTypeByMetadataName("Shop.AddKey+Error")
            ?.GetUnionCaseFactories()
            .Single()
            .Parameters[0]
            .Type.Name;

    private static string[] Sources(RunResult run)
        => run
            .Result.GeneratedSources.OrderBy(static item => item.HintName, StringComparer.Ordinal)
            .Select(static item => item.HintName + "\n" + item.SourceText)
            .ToArray();
}
