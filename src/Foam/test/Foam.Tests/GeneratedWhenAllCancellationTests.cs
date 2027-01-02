using System.Threading.Tasks.Sources;
using Foam.ForwardingFixtures;
using Foam.Resilience;
using Foam.Testing;
using static Foam.Flow;
using Branch = System.Func<Foam.StepContext, System.Threading.Tasks.ValueTask<Foam.Result<int>>>;
using CleanupBranch = System.Func<Foam.StepContext, System.Threading.Tasks.ValueTask<int>>;

namespace Foam.Tests;

public sealed class GeneratedWhenAllCancellationTests
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    [Fact]
    public Task RunAsync_Should_StartInOrderOnTheCallerAndIsolateAmbientState()
        => CompareGroup(
            4,
            async start =>
            {
                var ambient = new AsyncLocal<int> { Value = -1 };
                var thread = Environment.CurrentManagedThreadId;
                var starts = new List<(int Branch, int Thread, int Ambient)>();
                var release = Gate();
                var branches = Enumerable
                    .Range(0, 4)
                    .Select<int, Branch>(branch =>
                        async _ =>
                        {
                            starts.Add((branch, Environment.CurrentManagedThreadId, ambient.Value));
                            ambient.Value = branch;
                            await release.Task;
                            Assert.Equal(branch, ambient.Value);
                            return Ok(branch);
                        }
                    )
                    .ToArray();

                var run = start(branches, default);
                try
                {
                    Assert.Equal([(0, thread, -1), (1, thread, -1), (2, thread, -1), (3, thread, -1)], starts);
                    Assert.False(run.IsCompleted);
                    Assert.Equal(-1, ambient.Value);
                }
                finally
                {
                    release.TrySetResult();
                }

                Assert.Equal(0, (await Bounded(run)).Value);
                Assert.Equal(-1, ambient.Value);
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RunAsync_Should_StopAdmission_When_ABranchFailsInline(bool throws)
        => CompareGroup(
            4,
            async start =>
            {
                var failure = new object();
                var fault = new InvalidOperationException("inline");
                var laterStarts = 0;
                Branch later = _ => new(Ok(++laterStarts));
                var run = start(
                    [static _ => new(Ok(1)), _ => throws ? throw fault : new(Error(failure)), later, later],
                    default);

                if (throws)
                {
                    Assert.Same(fault, await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run)));
                }
                else
                {
                    Assert.Same(failure, (await Bounded(run)).Error.Value);
                }

                Assert.Equal(0, laterStarts);
            });

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public Task RunAsync_Should_ClassifyOwnCancellationAtObservation(int arity, bool delayDelivery)
        => CompareGroup(
            arity,
            async start =>
            {
                var delivery = new DelayedDelivery();
                var own = new OperationCanceledException(new CancellationToken(canceled: true));
                var releaseFailure = Gate();
                var cancellationRequested = Gate();
                var failure = new object();
                CancellationToken inner = default;
                var branches = new Branch[arity];
                Array.Fill(branches, static _ => new(Ok(1)));
                branches[0] = context =>
                {
                    inner = context.CancellationToken;
                    return delivery.Pending;
                };
                branches[^1] = async _ =>
                {
                    await releaseFailure.Task;
                    return Error(failure);
                };

                var run = start(branches, default);
                using var registration = inner.Register(cancellationRequested.SetResult);
                try
                {
                    // Publish the terminal state while the group is live, but hold the continuation.
                    delivery.Publish(own);
                    Assert.True(delivery.Pending.IsCanceled);
                    Assert.False(inner.IsCancellationRequested);
                    if (delayDelivery)
                    {
                        releaseFailure.SetResult();
                        await Bounded(cancellationRequested.Task);
                        Assert.False(run.IsCompleted);
                        delivery.Deliver();
                        Assert.Same(failure, (await Bounded(run)).Error.Value);
                    }
                    else
                    {
                        delivery.Deliver();
                        await Bounded(cancellationRequested.Task);
                        Assert.False(run.IsCompleted);
                        releaseFailure.SetResult();
                        Assert.Same(own, await Assert.ThrowsAsync<OperationCanceledException>(() => Bounded(run)));
                    }
                }
                finally
                {
                    delivery.Deliver();
                    releaseFailure.TrySetResult();
                }
            });

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public Task RunAsync_Should_JoinAfterCallerCancellationAndRethrowTheCallerToken(int arity, bool branchesThrow)
        => CompareGroup(
            arity,
            async start =>
            {
                using var caller = new CancellationTokenSource();
                var release = Gate();
                var tokens = new List<CancellationToken>();
                var branches = new Branch[arity];
                Array.Fill(
                    branches,
                    async context =>
                    {
                        var token = context.CancellationToken;
                        Assert.Equal(token, context.GetScoped<CancellationToken>());
                        tokens.Add(token);
                        await release.Task;
                        if (branchesThrow)
                        {
                            token.ThrowIfCancellationRequested();
                        }

                        return Ok(1);
                    });

                var run = start(branches, StepRuntime.Default.CreateContext(cancellationToken: caller.Token));
                try
                {
                    Assert.Equal(arity, tokens.Count);
                    Assert.All(tokens, token => Assert.Equal(tokens[0], token));
                    Assert.True(tokens[0].CanBeCanceled);
                    Assert.NotEqual(caller.Token, tokens[0]);
                    caller.Cancel();
                    Assert.True(tokens[0].IsCancellationRequested);
                    Assert.False(run.IsCompleted);
                }
                finally
                {
                    release.TrySetResult();
                }

                var fault = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bounded(run));
                Assert.Equal(caller.Token, fault.CancellationToken);
            });

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public Task RunAsync_Should_SkipEveryBranchWhenTheCallerIsAlreadyCanceled(int arity)
        => CompareGroup(
            arity,
            async start =>
            {
                using var caller = new CancellationTokenSource();
                caller.Cancel();
                var branches = new Branch[arity];
                Array.Fill(branches, static _ => throw new InvalidOperationException("Branch was admitted."));

                var fault = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    Bounded(start(branches, StepRuntime.Default.CreateContext(cancellationToken: caller.Token)))
                );
                Assert.Equal(caller.Token, fault.CancellationToken);
            });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task RunAsync_Should_PreferExceptionThenFailureInWrittenOrderOverCallerCancellation(
        bool firstThrows,
        bool lastThrows)
        => CompareGroup(
            4,
            async start =>
            {
                using var caller = new CancellationTokenSource();
                var releaseFirst = Gate();
                var releaseLast = Gate();
                var canceled = Gate();
                var firstFailure = new object();
                var lastFailure = new object();
                var firstFault = new InvalidOperationException("first");
                var lastFault = new InvalidOperationException("last");
                CancellationToken inner = default;
                var run = start(
                    [
                        async context =>
                        {
                            inner = context.CancellationToken;
                            await releaseFirst.Task;
                            return firstThrows ? throw firstFault : Error(firstFailure);
                        },
                        static _ => new(Ok(2)),
                        static _ => new(Ok(3)),
                        async _ =>
                        {
                            await releaseLast.Task;
                            return lastThrows ? throw lastFault : Error(lastFailure);
                        }
                    ],
                    StepRuntime.Default.CreateContext(cancellationToken: caller.Token));
                using var registration = inner.Register(canceled.SetResult);
                try
                {
                    releaseLast.SetResult();
                    await Bounded(canceled.Task);
                    Assert.False(run.IsCompleted);
                    caller.Cancel();
                }
                finally
                {
                    releaseFirst.TrySetResult();
                }

                if (lastThrows)
                {
                    var fault = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));
                    Assert.Same(firstThrows ? firstFault : lastFault, fault);
                }
                else
                {
                    Assert.Same(firstFailure, (await Bounded(run)).Error.Value);
                }
            });

    [Fact]
    public Task RunAsync_Should_JoinNestedCleanupWhenAnOuterSiblingFails()
        => CompareExecutors(
            WhenAllCancellationNested.Plan,
            async start =>
            {
                var releaseFailure = Gate();
                var cleanupEntered = Gate();
                var releaseCleanup = Gate();
                var blocked = Gate();
                var failure = new object();
                var canceledBodies = 0;
                Branch body = async context =>
                {
                    try
                    {
                        await blocked.Task.WaitAsync(context.CancellationToken);
                        return Ok(1);
                    }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Increment(ref canceledBodies);
                        throw;
                    }
                };
                var root = new WhenAllCancellationNested(
                    body,
                    async context =>
                    {
                        Assert.Equal(CancellationToken.None, context.CancellationToken);
                        Assert.Equal(CancellationToken.None, context.GetScoped<CancellationToken>());
                        cleanupEntered.SetResult();
                        await releaseCleanup.Task;
                        return 0;
                    },
                    async _ =>
                    {
                        await releaseFailure.Task;
                        return Error(failure);
                    });

                var run = start(root, default);
                try
                {
                    releaseFailure.SetResult();
                    await Bounded(cleanupEntered.Task);
                    Assert.False(run.IsCompleted);
                }
                finally
                {
                    releaseCleanup.TrySetResult();
                }

                Assert.Same(failure, (await Bounded(run)).Error.Value);
                Assert.Equal(2, canceledBodies);
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RunAsync_Should_DeferCancellationDuringCleanupButStillStopInlineAdmission(bool inline)
        => CompareExecutors(
            WhenAllCancellationDeferred.Plan,
            async start =>
            {
                var releaseFault = Gate();
                var releaseSibling = Gate();
                var fault = new InvalidOperationException("cleanup");
                var started = false;
                var joined = false;
                CleanupBranch first = inline
                    ? _ => throw fault
                    : async _ =>
                    {
                        await releaseFault.Task;
                        throw fault;
                    };
                var root = new WhenAllCancellationDeferred(
                    first,
                    async context =>
                    {
                        Assert.Equal(CancellationToken.None, context.CancellationToken);
                        Assert.Equal(CancellationToken.None, context.GetScoped<CancellationToken>());
                        started = true;
                        await releaseSibling.Task;
                        joined = true;
                        return 1;
                    });

                var run = start(root, default);
                try
                {
                    Assert.Equal(!inline, started);
                    releaseFault.SetResult();
                    if (!inline)
                    {
                        Assert.False(run.IsCompleted);
                    }
                }
                finally
                {
                    releaseSibling.TrySetResult();
                }

                Assert.Same(fault, await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run)));
                Assert.Equal(!inline, joined);
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RunAsync_Should_AttributeTheCallbackFaultToTheBranchRequestingCancellation(bool earlierThrows)
        => CompareGroup(
            3,
            async start =>
            {
                var releaseFirst = Gate();
                var releaseFailure = Gate();
                var notified = Gate();
                var callbackFault = new ArgumentException("callback");
                var earlierFault = new InvalidOperationException("earlier");
                CancellationToken inner = default;
                var run = start(
                    [
                        async context =>
                        {
                            inner = context.CancellationToken;
                            await releaseFirst.Task;
                            return earlierThrows ? throw earlierFault : Ok(1);
                        },
                        static _ => new(Ok(2)),
                        async _ =>
                        {
                            await releaseFailure.Task;
                            return Error("later");
                        }
                    ],
                    default);
                using var registration = inner.Register(() =>
                {
                    notified.SetResult();
                    throw callbackFault;
                });
                try
                {
                    releaseFailure.SetResult();
                    await Bounded(notified.Task);
                    Assert.False(run.IsCompleted);
                }
                finally
                {
                    releaseFirst.TrySetResult();
                }

                if (earlierThrows)
                {
                    Assert.Same(earlierFault, await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run)));
                }
                else
                {
                    var fault = await Assert.ThrowsAsync<AggregateException>(() => Bounded(run));
                    Assert.Same(callbackFault, Assert.Single(fault.InnerExceptions));
                }
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RunAsync_Should_TranslateTimeoutInsideOrOutsideTheGroup(bool inside)
        => CompareExecutors(
            WhenAllCancellationTimeout.Plan,
            async start =>
            {
                var clock = new TriggeredTimeProvider();
                var started = 0;
                var intercepted = 0;
                var blocked = Gate();
                Branch slow = async context =>
                {
                    Interlocked.Increment(ref started);
                    try
                    {
                        await blocked.Task.WaitAsync(context.CancellationToken);
                        return Ok(1);
                    }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Increment(ref intercepted);
                        throw;
                    }
                };
                var run = start(new WhenAllCancellationTimeout(slow, clock, inside), default);
                try
                {
                    Assert.Equal(2, started);
                    clock.Expire();
                    Assert.Equal(new TimedOut(WhenAllCancellationTimeout.Duration), (await Bounded(run)).Error.Value);
                    Assert.Equal(2, intercepted);
                }
                finally
                {
                    blocked.TrySetResult();
                }
            });

    private static Task CompareGroup(int arity, Func<Func<Branch[], StepContext, Task<Result<int>>>, Task> verify)
        => arity switch
        {
            2 => CompareExecutors(
                WhenAllCancellationPair.Plan,
                start => verify((branches, context) => start(new(branches), context))),
            3 => CompareExecutors(
                WhenAllCancellationTriple.Plan,
                start => verify((branches, context) => start(new(branches), context))),
            4 => CompareExecutors(
                WhenAllCancellationQuad.Plan,
                start => verify((branches, context) => start(new(branches), context))),
            _ => throw new ArgumentOutOfRangeException(nameof(arity))
        };

    private static async Task CompareExecutors<TRoot, TResult>(
        Plan<TRoot, TResult> plan,
        Func<Func<TRoot, StepContext, Task<Result<TResult>>>, Task> verify)
        where TRoot : IStep<TResult>
    {
        Assert.True(plan.Root.HasCompiledMethod);
        var walk = plan.WithoutCompiledMethods();
        Assert.False(walk.Root.HasCompiledMethod);
        foreach (var selected in new[] { plan, walk })
        {
            await verify((root, context) => StepRuntime.Default.RunAsync(selected, root, context).AsTask());
        }
    }

    private static Task Bounded(Task task) => task.WaitAsync(s_limit, TestContext.Current.CancellationToken);

    private static Task<T> Bounded<T>(Task<T> task) => task.WaitAsync(s_limit, TestContext.Current.CancellationToken);

    private sealed class DelayedDelivery : IValueTaskSource<Result<int>>
    {
        private readonly TaskCompletionSource _delivery = Gate();
        private ManualResetValueTaskSourceCore<Result<int>> _completion = new()
        {
            RunContinuationsAsynchronously = true
        };

        public ValueTask<Result<int>> Pending => new(this, _completion.Version);

        public void Publish(OperationCanceledException exception) => _completion.SetException(exception);

        public void Deliver() => _delivery.TrySetResult();

        public Result<int> GetResult(short token) => _completion.GetResult(token);

        public ValueTaskSourceStatus GetStatus(short token) => _completion.GetStatus(token);

        public void OnCompleted(
            Action<object?> continuation,
            object? state,
            short token,
            ValueTaskSourceOnCompletedFlags flags)
            => _completion.OnCompleted(ignored => _ = DeliverAsync(continuation, state), null, token, flags);

        private async Task DeliverAsync(Action<object?> continuation, object? state)
        {
            await _delivery.Task.ConfigureAwait(false);
            continuation(state);
        }
    }

    private sealed class TriggeredTimeProvider : TimeProvider
    {
        private OneShot? _timer;

        public void Expire() => Assert.IsType<OneShot>(_timer).Fire();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Null(_timer);
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            return _timer = new(callback, state);
        }

        private sealed class OneShot(TimerCallback callback, object? state) : ITimer
        {
            private int _completed;

            public void Fire()
            {
                if (Interlocked.Exchange(ref _completed, 1) == 0)
                {
                    callback(state);
                }
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

            public void Dispose() => Interlocked.Exchange(ref _completed, 1);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

[Step]
internal sealed partial record WhenAllCancellationPair(Branch[] Branches)
{
    private IStep<int> Execute()
        => WhenAll(
                CancellationBranches.RunWhenAllCancellationBranch(Branches[0]),
                CancellationBranches.RunWhenAllCancellationBranch(Branches[1]))
            .Map(static pair => pair.Item1);
}

[Step]
internal sealed partial record WhenAllCancellationTriple(Branch[] Branches)
{
    private IStep<int> Execute()
        => WhenAll(
                CancellationBranches.RunWhenAllCancellationBranch(Branches[0]),
                CancellationBranches.RunWhenAllCancellationBranch(Branches[1]),
                CancellationBranches.RunWhenAllCancellationBranch(Branches[2]))
            .Map(static triple => triple.Item1);
}

[Step]
internal sealed partial record WhenAllCancellationQuad(Branch[] Branches)
{
    private IStep<int> Execute()
        => WhenAll(
                CancellationBranches.RunWhenAllCancellationBranch(Branches[0]),
                CancellationBranches.RunWhenAllCancellationBranch(Branches[1]),
                CancellationBranches.RunWhenAllCancellationBranch(Branches[2]),
                CancellationBranches.RunWhenAllCancellationBranch(Branches[3]))
            .Map(static quad => quad.Item1);
}

[Step]
internal sealed partial record WhenAllCancellationNested(Branch Body, CleanupBranch Cleanup, Branch Failure)
{
    private IStep<((int, int), int)> Execute()
        => WhenAll(
            WhenAll(
                CancellationBranches
                    .RunWhenAllCancellationBranch(Body)
                    .Finally(new RunWhenAllCleanupBranch(Cleanup).Map(static _ => default(Unit))),
                CancellationBranches.RunWhenAllCancellationBranch(Body)),
            CancellationBranches.RunWhenAllCancellationBranch(Failure));
}

[Step]
internal sealed partial record WhenAllCancellationDeferred(CleanupBranch First, CleanupBranch Second)
{
    private IStep<int> Execute()
        => Ok(1)
            .Finally(
                WhenAll(new RunWhenAllCleanupBranch(First), new RunWhenAllCleanupBranch(Second))
                    .Map(static _ => default(Unit)));
}

[Step]
internal sealed partial record WhenAllCancellationTimeout(Branch Slow, TimeProvider Clock, bool Inside)
{
    internal static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);

    private IStep<(int, int)> Execute()
        => Provide(
            Inside
                ? WhenAll(
                    CancellationBranches.RunWhenAllCancellationBranch(Slow).Timeout(Duration),
                    CancellationBranches.RunWhenAllCancellationBranch(Slow))
                : WhenAll(
                        CancellationBranches.RunWhenAllCancellationBranch(Slow),
                        CancellationBranches.RunWhenAllCancellationBranch(Slow))
                    .Timeout(Duration),
            Clock);
}

[Step]
internal sealed partial record RunWhenAllCleanupBranch(CleanupBranch Body)
{
    private ValueTask<int> Execute(StepContext context) => Body(context);
}
