using System.ComponentModel;
using System.Reflection;
using Foam.Testing.Compilation;
using static Foam.Flow;
using static Foam.Tests.RunSurface.Steps;

namespace Foam.Tests.RunSurface;

public sealed class RunSurfaceTests
{
    [Theory]
    [InlineData("await new StepExecutor().ExecuteAsync(GetProject(1));")]
    [InlineData("_ = new StepContext();")]
    public void Compilation_Should_Succeed_When_UserCodeKeepsToTheRunSurface(string statement)
    {
        // act
        var result = FoamCompilation.Verify(Caller(statement));

        // assert
        result.ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData("_ = new StepContext(services: null);", "CS1739")]
    [InlineData("_ = new StepContext(null, default);", "CS1729")]
    [InlineData("_ = new StepContext(cancellationToken: default);", "CS1739")]
    [InlineData("await Flow.RunAsync(GetProject(1), default);", "CS0117")]
    [InlineData("await PlanExecutor.RunAsync(Project.Plan, new Project(1), default);", "CS0103")]
    public void Compilation_Should_Fail_When_UserCodeUsesARemovedMember(string statement, string error)
    {
        // act
        var exception = Assert.Throws<InvalidOperationException>(() => FoamCompilation.Verify(Caller(statement)));

        // assert
        Assert.Contains(error, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(IStep<int>), "RunAsync")]
    [InlineData(typeof(RunSurfaceNumber), "RunAsync")]
    [InlineData(typeof(RunSurfaceSum), "RunAsync")]
    public void Member_Should_BeHiddenFromSuggestions_When_OnlyGeneratedCodeCallsIt(Type type, string name)
    {
        // act
        var attribute = type.GetMethod(name)!.GetCustomAttribute<EditorBrowsableAttribute>();

        // assert
        Assert.Equal(EditorBrowsableState.Never, attribute?.State);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RunThePlan_When_AHandwrittenStepHasOnlyAPlan()
    {
        // act
        var result = await new StepExecutor().ExecuteAsync(
            new HandwrittenNumber(41),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(41, result.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RunThePlan_When_AHandwrittenStepIsAChildOfAComposition()
    {
        // act
        var result = await new StepExecutor().ExecuteAsync(RunSurfaceSum(40), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnACanceledTask_When_TheDefaultEntryGetsACanceledToken()
    {
        // arrange
        IStep<int> step = new HandwrittenNumber(1);
        var context = StepRuntime.Default.CreateContext(cancellationToken: new CancellationToken(canceled: true));

        // act
        var pending = step.RunAsync(context);

        // assert
        Assert.True(pending.IsCanceled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.AsTask());
    }

    [Fact]
    public async Task ExecuteAsync_Should_ThrowFOAM930_When_AMarkedPlanHasNoStepEntry()
    {
        // arrange
        IStep<int> step = new MarkedWithoutEntry();

        // act
        var executed = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new StepExecutor().ExecuteAsync(step, TestContext.Current.CancellationToken)
        );
        var direct = Assert.Throws<InvalidOperationException>(() => { _ = step.RunAsync(default); });

        // assert
        Assert.Equal("FOAM930", executed.Data["foam.code"]);
        Assert.Equal("FOAM930", direct.Data["foam.code"]);
    }

    [Fact]
    public void CreateContext_Should_BindTheRuntime()
    {
        // arrange
        var runtime = new StepRuntime();

        // act
        var context = runtime.CreateContext(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Same(runtime, context.Runtime);
    }

    private static string Caller(string statement)
        => $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Steps;

            [Step]
            public sealed partial record Project(int Id)
            {
                private Result<string> Execute() => Flow.Ok("Draft");
            }

            [Step]
            public sealed partial record GetProject(int Id)
            {
                private IStep<string> Execute() => Project(Id);
            }

            public static class Caller
            {
                public static async Task RunAsync()
                {
                    await Task.Yield();
                    {{statement}}
                }
            }
            """;

    private sealed class MarkedWithoutEntry : IStep<int>
    {
        private static readonly Plan<MarkedWithoutEntry, int> s_plan = new(
            PlanNode.LeafAsync<MarkedWithoutEntry, int>(static (ref _, _) => new(Ok(1)), CallContract.Empty, []))
        {
            IsRunByStepEntry = true
        };

        IPlan<int> IStep<int>.Plan => s_plan;
    }
}

[Step]
internal sealed partial record RunSurfaceNumber(int Number)
{
    private int Execute() => Number;
}

[Step]
internal sealed partial record RunSurfaceSum(int Start)
{
    private IStep<int> Execute() => new HandwrittenNumber(Start).Then(number => new HandwrittenValue(number + 2));
}

internal sealed class HandwrittenNumber(int value) : IStep<int>
{
    private static readonly Plan<HandwrittenNumber, int> s_plan = new(
        PlanNode.LeafAsync<HandwrittenNumber, int>(
            static (ref step, _) => new(Ok(step.Value)),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private int Value => value;
}

internal readonly record struct HandwrittenValue(int Value) : IStep<int>
{
    private static readonly Plan<HandwrittenValue, int> s_plan = new(
        PlanNode.LeafAsync<HandwrittenValue, int>(static (ref step, _) => new(Ok(step.Value)), CallContract.Empty, []));

    IPlan<int> IStep<int>.Plan => s_plan;
}
