using static Foam.Flow;

namespace Foam.Tests;

public sealed class ExecutionHelperTests
{
    public enum Outcome
    {
        Success,
        Failure,
        Throw
    }

    public static TheoryData<Outcome, Outcome> Outcomes
        => new()
        {
            { Outcome.Success, Outcome.Success },
            { Outcome.Success, Outcome.Failure },
            { Outcome.Success, Outcome.Throw },
            { Outcome.Failure, Outcome.Success },
            { Outcome.Failure, Outcome.Failure },
            { Outcome.Failure, Outcome.Throw },
            { Outcome.Throw, Outcome.Success },
            { Outcome.Throw, Outcome.Failure },
            { Outcome.Throw, Outcome.Throw }
        };

    [Theory]
    [MemberData(nameof(Outcomes))]
    public async Task RunFinallyAsync_Should_PreserveBothOutcomes_When_BodyOrCleanupFails(Outcome body, Outcome release)
    {
        // arrange
        var probe = new FaultProbe(body, release);
        Result<int> result = default;

        // act
        var error = await Record.ExceptionAsync(async () =>
        {
            result = await StepRuntime.Default.RunFinallyAsync<FaultOperations, int>(new(probe), default);
        });

        // assert
        AssertOutcomes(probe, result, error);
    }

    [Theory]
    [MemberData(nameof(Outcomes))]
    public async Task RunUsingAsync_Should_PreserveBothOutcomes_When_BodyOrReleaseFails(Outcome body, Outcome release)
    {
        // arrange
        var probe = new FaultProbe(body, release);
        Result<int> result = default;

        // act
        var error = await Record.ExceptionAsync(async () =>
        {
            result = await StepRuntime.Default.RunUsingAsync<FaultOperations, int, int>(new(probe), default);
        });

        // assert
        AssertOutcomes(probe, result, error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunUsingAsync_Should_SkipBodyAndRelease_When_AcquireFails(bool throws)
    {
        // arrange
        var probe = new FaultProbe(Outcome.Success, Outcome.Success);
        var result = default(Result<int>);

        // act
        var error = await Record.ExceptionAsync(async () =>
        {
            result = await StepRuntime.Default.RunUsingAsync<FaultOperations, int, int>(
                new(probe, throws ? Outcome.Throw : Outcome.Failure),
                default);
        });

        // assert
        Assert.False(probe.BodyRan);
        Assert.False(probe.CleanupRan);
        if (throws)
        {
            Assert.Same(probe.BodyError, error);
        }
        else
        {
            Assert.Null(error);
            Assert.Equal(probe.BodyFailure, result.Error);
        }
    }

    [Fact]
    public async Task RunFinallyAsync_Should_DeferCancellation_When_BodyIsCanceled()
    {
        // arrange
        using var source = new CancellationTokenSource();
        var phases = new List<string>();
        var context = StepRuntime.Default.CreateContext(cancellationToken: source.Token);

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await StepRuntime.Default.RunFinallyAsync<CancelingOperations, int>(new(source, phases), context)
        );

        // assert
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(["body", "cleanup"], phases);
    }

    [Fact]
    public async Task RunFinallyAsync_Should_DeferCancellation_When_CleanupSuspends()
    {
        // arrange
        using var source = new CancellationTokenSource();
        var operations = new TokenOperations(source, null, false);

        // act
        var result = await StepRuntime.Default.RunProvideAsync<TokenOperations, CancellationToken, int>(
            operations,
            default);

        // assert
        Assert.True(source.IsCancellationRequested);
        Assert.Equal(1, result.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunProvideWithCancellationAsync_Should_DistinguishBodyCancellationFromCleanupFault_When_TokensMatch(
        bool cleanupThrows)
    {
        // arrange
        using var source = new CancellationTokenSource();
        var cancellation = new OperationCanceledException(source.Token);
        var operations = new TokenOperations(source, cancellation, cleanupThrows);
        Result<int> result = default;

        // act
        var error = await Record.ExceptionAsync(async () =>
        {
            result = await StepRuntime.Default.RunProvideWithCancellationAsync<TokenOperations, CancellationToken, int>(
                operations,
                default);
        });

        // assert
        if (cleanupThrows)
        {
            var cleanup = Assert.IsType<CleanupException>(error);
            Assert.Same(cancellation, cleanup.InnerException);
            Assert.Null(cleanup.BodyException);
            Assert.Null(cleanup.BodyFailure);
            Assert.Equal("FOAM923", cleanup.Data["foam.code"]);
        }
        else
        {
            Assert.Null(error);
            Assert.Equal("translated", result.Error.Value);
        }
    }

    [Fact]
    public async Task RunProvideWithCancellationAsync_Should_PropagateOuterCancellation_When_BothTokensAreCanceled()
    {
        // arrange
        using var outer = new CancellationTokenSource();
        using var inner = new CancellationTokenSource();
        outer.Cancel();
        var operations = new TokenOperations(inner, new OperationCanceledException(inner.Token), false);
        var context = StepRuntime.Default.CreateContext(cancellationToken: outer.Token);

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await StepRuntime.Default.RunProvideWithCancellationAsync<TokenOperations, CancellationToken, int>(
                operations,
                context)
        );

        // assert
        Assert.True(inner.IsCancellationRequested);
        Assert.Equal(outer.Token, error.CancellationToken);
    }

    [Fact]
    public async Task RunProvideAsync_Should_ScopeTheResource_When_TheBodyRuns()
    {
        // arrange
        var context = new StepContext();
        var operations = new StringOperations("resource");

        // act
        var result = await StepRuntime.Default.RunProvideAsync<StringOperations, string, string>(operations, context);

        // assert
        Assert.Equal("resource", result.Value);
        Assert.Null(context.FindScoped<string>());
    }

    [Fact]
    public async Task RunProvideAsync_Should_RejectNull_When_AcquireSucceedsWithNull()
    {
        // arrange
        var operations = new StringOperations(null!);

        // act
        var error = await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await StepRuntime.Default.RunProvideAsync<StringOperations, string, string>(operations, default)
        );

        // assert
        Assert.Equal("FOAM907", error.Data["foam.code"]);
        Assert.False(error.Data.Contains("foam.location"));
    }

    [Fact]
    public async Task RunUsingAsync_Should_ReleaseTheOuterResource_When_TheInnerReleaseFails()
    {
        // arrange
        var released = new List<int>();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await StepRuntime.Default.RunUsingAsync<NestedUsingOperations, int, int>(new(released, 1), default)
        );

        // assert
        Assert.Equal("FOAM906", error.Data["foam.code"]);
        Assert.Equal([2, 1], released);
    }

    private static void AssertOutcomes(FaultProbe probe, Result<int> result, Exception? error)
    {
        Assert.True(probe.CleanupRan);
        if (probe.BodyOutcome != Outcome.Success && probe.CleanupOutcome != Outcome.Success)
        {
            var combined = Assert.IsType<CleanupException>(error);
            Assert.Equal("FOAM917", combined.Data["foam.code"]);
            Assert.False(combined.Data.Contains("foam.location"));
            Assert.Equal(
                probe.BodyOutcome == Outcome.Failure ? probe.BodyFailure : (Failure?)null,
                combined.BodyFailure);
            Assert.Same(probe.BodyOutcome == Outcome.Throw ? probe.BodyError : null, combined.BodyException);
            error = combined.InnerException;
        }

        if (probe.CleanupOutcome == Outcome.Throw)
        {
            Assert.Same(probe.CleanupError, error);
        }
        else if (probe.CleanupOutcome == Outcome.Failure)
        {
            var invalid = Assert.IsType<InvalidOperationException>(error);
            Assert.Equal("FOAM906", invalid.Data["foam.code"]);
            Assert.False(invalid.Data.Contains("foam.location"));
            Assert.Contains("type 'int'", invalid.Message);
        }
        else if (probe.BodyOutcome == Outcome.Throw)
        {
            Assert.Same(probe.BodyError, error);
        }
        else
        {
            Assert.Null(error);
            if (probe.BodyOutcome == Outcome.Failure)
            {
                Assert.Equal(probe.BodyFailure, result.Error);
            }
            else
            {
                Assert.Equal(1, result.Value);
            }
        }
    }

    private sealed class FaultProbe(Outcome body, Outcome cleanup)
    {
        public Outcome BodyOutcome => body;
        public Outcome CleanupOutcome => cleanup;
        public Failure BodyFailure { get; } = Error("body");
        public Exception BodyError { get; } = new InvalidOperationException();
        public Exception CleanupError { get; } = new ArgumentException();
        public bool BodyRan { get; private set; }
        public bool CleanupRan { get; private set; }

        public Result<int> Body()
        {
            BodyRan = true;
            return body switch
            {
                Outcome.Throw => throw BodyError,
                Outcome.Failure => BodyFailure,
                _ => Ok(1)
            };
        }

        public Result<Unit> Cleanup()
        {
            CleanupRan = true;
            return cleanup switch
            {
                Outcome.Throw => throw CleanupError,
                Outcome.Failure => Error(42),
                _ => Ok()
            };
        }
    }

    private readonly struct FaultOperations(FaultProbe probe, Outcome acquire = Outcome.Success)
        : IAsyncFinallyOperations<int>
        , IAsyncUsingOperations<int, int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public async ValueTask<Result<int>> Acquire(StepContext context)
        {
            await Task.Yield();
            return acquire switch
            {
                Outcome.Throw => throw probe.BodyError,
                Outcome.Failure => probe.BodyFailure,
                _ => Ok(1)
            };
        }

        public async ValueTask<Result<int>> Body(StepContext context)
        {
            await Task.Yield();
            return probe.Body();
        }

        public async ValueTask<Result<Unit>> Cleanup(StepContext context)
        {
            await Task.Yield();
            return probe.Cleanup();
        }

        public ValueTask<Result<int>> Body(int resource, StepContext context) => Body(context);

        public ValueTask<Result<Unit>> Release(int resource, StepContext context) => Cleanup(context);
    }

    private readonly struct CancelingOperations(CancellationTokenSource source, List<string> phases)
        : IAsyncFinallyOperations<int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Body(StepContext context)
        {
            phases.Add("body");
            source.Cancel();
            context.CancellationToken.ThrowIfCancellationRequested();
            return new(Ok(1));
        }

        public ValueTask<Result<Unit>> Cleanup(StepContext context)
        {
            Assert.Equal(CancellationToken.None, context.CancellationToken);
            phases.Add("cleanup");
            return new(Ok());
        }
    }

    private readonly struct TokenOperations(
        CancellationTokenSource source,
        OperationCanceledException? cancellation,
        bool cleanupThrows) : IAsyncProvideCancellationOperations<CancellationToken, int>, IAsyncFinallyOperations<int>
    {
        public PlanNode? ResourceSite => null;
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<CancellationToken>> Acquire(StepContext context) => new(Ok(source.Token));

        public ValueTask<Result<int>> Body(StepContext context)
            => StepRuntime.Default.RunFinallyAsync<TokenOperations, int>(this, context);

        public Failure OnCancellation() => Error("translated");

        ValueTask<Result<int>> IAsyncFinallyOperations<int>.Body(StepContext context)
        {
            if (cancellation is not null && !cleanupThrows)
            {
                source.Cancel();
                throw cancellation;
            }

            return new(Ok(1));
        }

        public async ValueTask<Result<Unit>> Cleanup(StepContext deferred)
        {
            await Task.Yield();
            if (cancellation is null || cleanupThrows)
            {
                source.Cancel();
                Assert.Equal(CancellationToken.None, deferred.CancellationToken);
                Assert.Equal(CancellationToken.None, deferred.GetScoped<CancellationToken>());
                if (cancellation is not null)
                {
                    throw cancellation;
                }
            }

            return Ok();
        }
    }

    private readonly struct StringOperations(string resource) : IAsyncProvideOperations<string, string>
    {
        public PlanNode? ResourceSite => null;

        public ValueTask<Result<string>> Acquire(StepContext context) => new(Ok(resource));

        public ValueTask<Result<string>> Body(StepContext context) => new(Ok(context.GetScoped<string>()));
    }

    private readonly struct NestedUsingOperations(List<int> log, int resource) : IAsyncUsingOperations<int, int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Acquire(StepContext context) => new(Ok(resource));

        public ValueTask<Result<int>> Body(int value, StepContext context)
            => value == 2
                ? new(Ok(3))
                : StepRuntime.Default.RunUsingAsync<NestedUsingOperations, int, int>(new(log, 2), context);

        public async ValueTask<Result<Unit>> Release(int value, StepContext context)
        {
            await Task.Yield();
            log.Add(value);
            return value == 2 ? Error(42) : Ok();
        }
    }
}
