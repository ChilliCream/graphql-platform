using System.Runtime.CompilerServices;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class MapErrorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_TranslateTheFailure_When_TheSourceCancelsTheTokenBeforeReturning(bool suspend)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IStep<int> source = new CancelThenFail(cancellation, suspend ? gate.Task : Task.CompletedTask);
        var mapped = source.MapError(error =>
            error switch
            {
                Missing e => new Gone(e.Id),
                _ => error
            }
        );

        // act
        var pending = TestExecutor.ExecuteAsync(mapped, cancellationToken: cancellation.Token);
        gate.SetResult();
        var result = await pending;

        // assert
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(new Gone(42), result.Error.Value);
        Assert.Equal(typeof(Gone), result.Error.Type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_ReportAnInvalidResult_When_TheSelectorReturnsAStep(bool differentResultType)
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        Func<object, object> selector = _ => differentResultType ? (object)Ok("different result type") : Ok(7);
        var step = source.MapError(selector);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("FOAM925", error.Data["foam.code"]);
        Assert.Contains("MapError returned a step.", error.Message);
        Assert.Contains("Return the new error, or use OrElse to run a step.", error.Message);
    }

    [Fact]
    public async Task MapError_Should_UseTheFailure_When_TheSelectorReturnsAnUntypedFailure()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var step = source.MapError(_ => Error(new Gone(7)));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new Gone(7), result.Error.Value);
        Assert.Equal(typeof(Gone), result.Error.Type);
    }

    [Fact]
    public async Task MapError_Should_ReportAnInvalidResult_When_TheSelectorReturnsNull()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var step = source.MapError(_ => null!);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("FOAM925", error.Data["foam.code"]);
        Assert.Contains("MapError returned null. Return a non-null error or Error(newError).", error.Message);
    }

    [Fact]
    public async Task MapError_Should_ReportAnInvalidResult_When_TheSwitchSelectsNull()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var step = source.MapError(error =>
            error switch
            {
                Missing => null!,
                _ => error
            }
        );

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("FOAM925", error.Data["foam.code"]);
        Assert.Contains("MapError returned null. Return a non-null error or Error(newError).", error.Message);
    }

    [Fact]
    public async Task MapError_Should_ReplaceTheErrorByRuntimeType_When_ABaseArmMatches()
    {
        // arrange
        Replacement replacement = new Gone(7);
        IStep<int> source = (Result<int>)Error(new Denied());
        var calls = 0;
        var step = source.MapError(error =>
        {
            calls++;
            return error switch
            {
                Rejected => replacement,
                _ => error
            };
        });

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.Same(replacement, result.Error.Value);
        Assert.Equal(typeof(Gone), result.Error.Type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_PreserveTheOriginalError_When_TheSelectorPassesItOn(bool useSwitch)
    {
        // arrange
        var payload = new Denied();
        IStep<int> source = (Result<int>)Error<Rejected>(payload);
        var step = useSwitch
            ? source.MapError(error =>
                error switch
                {
                    Denied e when e.CanRetry => new Gone(7),
                    _ => error
                }
            )
            : source.MapError(error => error);

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Same(payload, result.Error.Value);
        Assert.Equal(typeof(Rejected), result.Error.Type);
    }

    [Fact]
    public async Task MapError_Should_UseTheWrappedValue_When_TheSelectorReturnsATaggedFailure()
    {
        // arrange
        var replacement = new Gone(7);
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var step = source.MapError(_ => Error<Replacement>(replacement));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Same(replacement, result.Error.Value);
        Assert.Equal(typeof(Replacement), result.Error.Type);
    }

    [Fact]
    public async Task MapError_Should_NotInvokeTheSelector_When_TheSourceSucceeds()
    {
        // arrange
        IStep<int> source = Ok(42);
        var step = source.MapError(_ => throw new InvalidOperationException("Selector should not run."));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task MapError_Should_NotInvokeTheSelector_When_TheSourceThrows()
    {
        // arrange
        var exception = new InvalidOperationException("Source threw.");
        IStep<int> source = new ThrowingStep(exception);
        var step = source.MapError(_ => throw new InvalidOperationException("Selector should not run."));

        // act
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Same(exception, thrown);
    }

    [Fact]
    public async Task MapError_Should_NotInvokeSourceOrSelector_When_TheCallerIsCanceled()
    {
        // arrange
        var token = new CancellationToken(canceled: true);
        IStep<int> source = new ThrowingStep(new InvalidOperationException("Source should not run."));
        var step = source.MapError(_ => throw new InvalidOperationException("Selector should not run."));

        // act
        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: token)
        );

        // assert
        Assert.Equal(token, thrown.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Should_HideFoamFrames_When_TheMapErrorSelectorThrows()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var step = source.MapError(static _ => ThrowFromSelector());

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        var trace = error.StackTrace!;
        Assert.Contains(nameof(ThrowFromSelector), trace);
        Assert.Contains(nameof(ExecuteAsync_Should_HideFoamFrames_When_TheMapErrorSelectorThrows), trace);
        Assert.DoesNotMatch(@"(?m)^\s+at Foam\.(?!Tests\.)", trace);
    }

    [Fact]
    public async Task MapError_Should_PassTheErrorOn_When_TheGuardIsFalse()
    {
        // arrange
        var payload = new Denied(CanRetry: false);
        IStep<int> source = (Result<int>)Error<Rejected>(payload);
        var calls = 0;
        var step = source.MapError(error =>
        {
            calls++;
            return error switch
            {
                Denied e when e.CanRetry => new Gone(7),
                _ => error
            };
        });

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.Same(payload, result.Error.Value);
        Assert.Equal(typeof(Rejected), result.Error.Type);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object ThrowFromSelector() => throw new InvalidOperationException("Selector failed.");

    private record Rejected;

    private sealed record Denied(bool CanRetry = false) : Rejected;

    private sealed record ThrowingStep(Exception Error) : IStep<int>
    {
        private static readonly Plan<ThrowingStep, int> s_plan = new(
            PlanNode.LeafAsync<ThrowingStep, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => throw Error;
    }

    private sealed record Missing(int Id);

    private abstract record Replacement;

    private sealed record Gone(int Id) : Replacement;

    private sealed record CancelThenFail(CancellationTokenSource Cancellation, Task Gate) : IStep<int>
    {
        private static readonly Plan<CancelThenFail, int> s_plan = new(
            PlanNode.LeafAsync<CancelThenFail, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            await Gate.ConfigureAwait(false);
            Cancellation.Cancel();
            return Error(new Missing(42));
        }
    }
}
