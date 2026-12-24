using Foam.Tests.FixedExecution;
using static Foam.Flow;

namespace Foam.Tests;

public class CompositionExecutionTests
{
    [Theory]
    [InlineData("fluent")]
    [InlineData("query")]
    public async Task RunAsync_Should_PreserveGrouping_When_TheCheckSuspends(string style)
    {
        // arrange
        var probe = new ExecutionProbe(suspend: true);
        var context = new StepContext();

        // act
        var actual = RunAsync(CreatePlan(style, probe), context);
        var suspendedAt = probe.Events.ToArray();
        probe.Resume();
        var result = await actual;

        // assert
        Assert.Equal(42, result.Value);
        Assert.Equal(["build seed:0", "seed:0", "build check:7", "check:7"], suspendedAt);
        Assert.Equal(["build seed:0", "seed:0", "build check:7", "check:7", "build finish:7", "finish:7"],
            probe.Events);
    }

    [Theory]
    [InlineData("fluent")]
    [InlineData("query")]
    public async Task RunAsync_Should_KeepTheTypedFailure_When_TheCheckRejects(string style)
    {
        // arrange
        var probe = new ExecutionProbe(reject: true);
        var context = new StepContext();

        // act
        var result = await RunAsync(CreatePlan(style, probe), context);

        // assert
        Assert.False(result.IsOk);
        Assert.Same(probe.Error, result.Error.Value);
        Assert.Equal(typeof(FixedRejection), result.Error.Type);
    }

    [Fact]
    public async Task RunAsync_Should_ConstructEagerOperandsBeforeDispatch_When_GroupsAreRightAssociated()
    {
        // arrange
        var probe = new ExecutionProbe();
        var context = new StepContext();

        // act
        var result = await RunAsync(new FixedEager(probe), context);

        // assert
        Assert.Equal(42, result.Value);
        Assert.Equal(["build seed:0", "build finish:0", "build finish:0", "seed:0", "finish:7", "finish:7"],
            probe.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_UseTheSelectedInterface_When_TheAuthorChoosesAnAlternateResult(bool useExplicitType)
    {
        // arrange
        var probe = new ExecutionProbe();
        IStep<int> plan = useExplicitType ? new FixedExplicitType(probe) : new FixedInterfaceCast(probe);

        // act
        var actual = await RunAsync(plan, default);

        // assert
        Assert.False(actual.IsOk);
        Assert.Same(probe.Error, actual.Error.Value);
        Assert.Equal(["build seed:0", "seed:0", "build finish:7", "finish:7", "alternate:7"], probe.Events);
    }

    [Fact]
    public async Task RunAsync_Should_PreserveConstruction_When_AWideEagerGroupSuspends()
    {
        // arrange
        var probe = new ExecutionProbe(suspend: true);
        var context = new StepContext();
        string[] construction = ["build check:0", .. Enumerable.Repeat("build finish:0", 7)];

        // act
        var pending = RunAsync(new FixedWideEager(probe), context);
        var suspendedAt = probe.Events.ToArray();
        probe.Resume();
        var result = await pending;

        // assert
        Assert.Equal([.. construction, "check:0"], suspendedAt);
        Assert.Equal([.. suspendedAt, .. Enumerable.Repeat("finish:0", 7)], probe.Events);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ConstructCallsInOrder_When_AWideSequenceDefersConstruction()
    {
        // arrange
        var probe = new ExecutionProbe();
        var context = new StepContext();

        // act
        var actual = await context.InvokeAsync(new FixedWideDeferred(probe));

        // assert
        Assert.Equal(42, actual.Value);
        Assert.Equal(["build seed:0", "seed:0", "build finish:7", "finish:7",
            .. Enumerable.Repeat(new[] { "build finish:7", "finish:7" }, 6).SelectMany(static calls => calls)],
            probe.Events);
    }

    [Fact]
    public async Task RunAsync_Should_StopBeforeConstructingNext_When_TheRequestIsCanceledAfterTheCheck()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var probe = new ExecutionProbe(suspend: true);
        var context = StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token);

        // act
        var pending = RunAsync(new FixedQuery(probe), context);
        cancellation.Cancel();
        probe.Resume();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.AsTask());

        // assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(["build seed:0", "seed:0", "build check:7", "check:7"], probe.Events);
    }

    [Fact]
    public async Task RunAsync_Should_PassTheOuterBinding_When_AnInnerQuerySelectsIt()
    {
        // arrange
        var context = new StepContext();
        IStep<int> plan = new FixedOuterSelection("value", new());

        // act
        var result = await context.InvokeAsync(plan);

        // assert
        Assert.Equal(5, result.Value);
    }

    private static ValueTask<Result<int>> RunAsync(
        IStep<int> plan,
        StepContext context)
        => context.InvokeAsync(plan);

    private static IStep<int> CreatePlan(string style, ExecutionProbe probe) => style switch
    {
        "fluent" => new FixedFluent(probe),
        "query" => new FixedQuery(probe),
        _ => throw new ArgumentOutOfRangeException(nameof(style))
    };
}
