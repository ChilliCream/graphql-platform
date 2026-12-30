using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class UnderscoreInputTests
{
    private const string Header = """
        using System.Linq;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Shop.Steps;
        namespace Shop;
        [Step] public sealed partial record Load(int Value) { private int Execute() => Value; }
        """;

    [Theory]
    [InlineData("Load(2).Then(_ => Load(7))", 7)]
    [InlineData("Load(2).Then(_ => Load(this._))", 9)]
    [InlineData("WhenAll(Load(2), Load(3)).Map((_, _) => _)", 9)]
    [InlineData("Load(2).Map(_ => _ = 5)", 5)]
    [InlineData("Load(_).Then(value => Load(value + _))", 18)]
    [InlineData("(Flag ? Ok(Load(2)) : Load(3)).Then(_ => Load(this._))", 9)]
    public async Task Generate_Should_PreserveBinding_When_ARecordInputIsAnUnderscore(string body, int expected)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""

                [Step] public sealed partial record Read(int _, bool Flag)
                {
                    private IStep<int> Execute() => {{body}};

                    public static async Task<int[]> Probe()
                        => [
                            (await StepRuntime.Default.RunAsync(Plan, new Read(9, true), default)).Value,
                            (await StepRuntime.Default.RunAsync(Plan.RewriteWithoutCompiledMethods(), new Read(9, true), default)).Value
                        ];
                }
                """);

        // act
        var result = await RunAsync(test);

        // assert
        Assert.Equal([expected, expected], result);
    }

    [Theory]
    [InlineData("new[] { 2 }.Select(_ => 7).Single()", 7)]
    [InlineData("Apply((_, _) => _)", 9)]
    [InlineData("_ = 2", 2)]
    [InlineData("_ + 1", 10)]
    public async Task Generate_Should_PreserveBinding_When_APrivateStepInputIsAnUnderscore(string body, int expected)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""

                [Step] public sealed partial record Read
                {
                    private IStep<int> Execute() => Load(2)
                        .Then(_ => ReadValue(9))
                        .Map(value => { _ = value; return value; });
                    private static IStep<int> ReadValue(int _) => Step(() => {{body}});
                    private static int Apply(System.Func<int, int, int> map) => map(2, 3);

                    public static async Task<int[]> Probe()
                        => [
                            (await StepRuntime.Default.RunAsync(Plan, new Read(), default)).Value,
                            (await StepRuntime.Default.RunAsync(Plan.RewriteWithoutCompiledMethods(), new Read(), default)).Value
                        ];
                }
                """);

        // act
        var result = await RunAsync(test);

        // assert
        Assert.Equal([expected, expected], result);
    }

    [Fact]
    public void Generate_Should_KeepThePlanCached_When_AnUnrelatedStepChanges()
    {
        // arrange
        const string other =
            "using Foam; [Step] public partial record Other " + "{ private IStep<int> Execute() => Flow.Ok(1); }";
        var test = new CompilationTest(
            Header
                + """

                [Step] public sealed partial record Read(int _)
                {
                    private IStep<int> Execute() => Load(2).Then(_ => Load(this._));
                }
                """);
        test.Add(other, "Other.cs");
        var before = test.Run();

        // act
        test.Replace("Other.cs", other.Replace("Ok(1)", "Ok(2)", StringComparison.Ordinal));
        var after = test.Run();

        // assert
        after.AssertValid();
        Assert.Equal(before.GetSource("Foam.PlanNodes.Shop.Read.0"), after.GetSource("Foam.PlanNodes.Shop.Read.0"));
        Assert.Equal(1, after.Count("Foam.PlanNodeVerdict", IncrementalStepRunReason.Cached));
        Assert.Equal(1, after.Count("Foam.PlanNodeVerdict", IncrementalStepRunReason.Modified));
    }

    private static async Task<int[]> RunAsync(CompilationTest test)
    {
        var run = test.Run();
        run.AssertValid();
        Assert.Contains(".WithCompiledAsync(", run.GetSource("Foam.PlanNodes.Shop.Read.0"));
        Assert.Empty(await run.AnalyzeAsync());
        using var stream = new MemoryStream();
        var emitted = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        stream.Position = 0;
        var load = new AssemblyLoadContext(nameof(UnderscoreInputTests), isCollectible: true);
        try
        {
            var type = load.LoadFromStream(stream).GetType("Shop.Read")!;
            return await (Task<int[]>)type.GetMethod("Probe")!.Invoke(null, null)!;
        }
        finally
        {
            load.Unload();
        }
    }
}
