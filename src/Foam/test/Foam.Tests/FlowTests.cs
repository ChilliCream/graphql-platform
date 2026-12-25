using static Foam.Flow;

namespace Foam.Tests;

public class FlowTests
{
    private sealed record Busy;
    private sealed record Broken;

    [Fact]
    public async Task Provide_Should_ScopeTheToken_When_RunningAChild()
    {
        // arrange
        using var scope = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        var read = new Probe<CancellationToken>(context => Ok(context.CancellationToken));
        var plan = Provide(read, scope.Token).Then(inner => read.Map(outer => (inner, outer)));

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: caller.Token);

        // assert
        Assert.Equal((scope.Token, caller.Token), result.Value);
    }

    [Fact]
    public async Task Provide_Should_PropagateUnrelatedCancellation_When_ScopedTokenIsAlsoCancelled()
    {
        // arrange
        using var scope = new CancellationTokenSource();
        var other = new CancellationToken(true);
        var child = new Probe<int>(_ =>
        {
            scope.Cancel();
            throw new OperationCanceledException(other);
        });
        var plan = Provide(child, scope.Token, () => Error(new Broken()));

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Equal(other, error.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provide_Should_RefuseTheBody_When_AResourceNodeReturnsNull(bool asynchronous)
    {
        // arrange
        var calls = 0;
        var resource = PlanNode.Ok<Result<int>, string>(static (ref _, _) => null!);
        PlanNode<Result<int>, int> body = asynchronous
            ? PlanNode.CallAsync<Result<int>, Result<int>, int>((ref _, _) => Ok(++calls))
            : PlanNode.Ok<Result<int>, int>((ref _, _) => ++calls);
        var plan = new Plan<Result<int>, int>(PlanNode.Provide(resource, body));
        var request = Ok(0);

        // act
        var error = await Record.ExceptionAsync(async () => await StepRuntime.Default.RunAsync(plan, request, default));

        // assert
        var diagnostic = Assert.IsType<ArgumentNullException>(error);
        Assert.Equal("FOAM907", diagnostic.Data["foam.code"]);
        Assert.Null(diagnostic.ParamName);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Using_Should_ReleaseOnConstructionFailure_When_BodyFactoryThrows()
    {
        // arrange
        var calls = new List<int>();
        var plan = Using<int, int>(Ok(2), _ => throw new ApplicationException(), n => new Probe<Unit>(_ =>
        {
            calls.Add(n);
            return Ok();
        }));

        // act
        await Assert.ThrowsAsync<ApplicationException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Equal([2], calls);
    }

    [Fact]
    public async Task Provide_Should_RestoreOuterValue_When_InnerScopeFinishes()
    {
        // arrange
        var read = new Probe<int>(ctx => Ok(ctx.GetScoped<int>()));
        var plan = Provide(
            from a in read
            from b in Provide(read, 2)
            from c in read
            select (a, b, c), 1);

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal((1, 2, 1), result.Value);
    }

    [Fact]
    public async Task OrElse_Should_IgnoreSuccessfulNull_When_ResultIsNullable()
    {
        // arrange
        var step = Ok<string?>(null).OrElse(failure => failure switch { Busy => Ok<string?>("fallback"), _ => failure });

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.True(result.IsOk);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Then_Should_MapBothArms_When_ReturningOkOrFail()
    {
        // arrange
        static IStep<int> Map(int id) => Ok(id).Then(x => x < 0 ? Error(new Broken()) : Ok(x * 2));

        // act
        var success = await TestExecutor.ExecuteAsync(Map(3), cancellationToken: TestContext.Current.CancellationToken);
        var failure = await TestExecutor.ExecuteAsync(
            Map(-1),
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(6, success.Value);
        Assert.IsType<Broken>(failure.Error.Value);
    }

    private sealed class Probe<T>(Func<StepContext, Result<T>> run) : IStep<T>
    {
        private static readonly Plan<Probe<T>, T> s_plan = new(
            PlanNode.LeafAsync<Probe<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private ValueTask<Result<T>> Execute(StepContext context) => new(run(context));
    }
}
