using System.Threading.Tasks.Sources;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class WhenAllTests
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task StartsOnCallerInWrittenOrderAndOverlapsAllFourBranches()
    {
        var thread = Environment.CurrentManagedThreadId;
        var starts = new List<(int Branch, int Thread)>();
        var release = Gate();
        var run = TestExecutor
            .ExecuteAsync(
                WhenAll(Branch(1, 10), Branch(2, "b"), Branch(3, 30L), Branch(4, true)),
                cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        var beforeRelease = starts.ToArray();
        var pending = !run.IsCompleted;
        release.SetResult();

        Assert.Equal([(1, thread), (2, thread), (3, thread), (4, thread)], beforeRelease);
        Assert.True(pending);
        Assert.Equal((10, "b", 30L, true), (await run.WaitAsync(s_limit, TestContext.Current.CancellationToken)).Value);

        Leaf<T> Branch<T>(int index, T value)
            => new(async _ =>
            {
                starts.Add((index, Environment.CurrentManagedThreadId));
                await release.Task;
                return Ok(value);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InlineFailureOrThrowStopsAdmission(bool throws)
    {
        var failure = new object();
        var fault = new InvalidOperationException("inline");
        var first = new Leaf<int>(_ => throws ? throw fault : new(Error(failure)));
        var unexpectedStarts = 0;
        var later = new Leaf<int>(_ => new(Ok(++unexpectedStarts)));
        var run = TestExecutor
            .ExecuteAsync(WhenAll(Ok(1), first, later, later), cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();

        if (throws)
        {
            Assert.Same(
                fault,
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    run.WaitAsync(s_limit, TestContext.Current.CancellationToken)
                ));
        }
        else
        {
            Assert.Same(failure, (await run.WaitAsync(s_limit, TestContext.Current.CancellationToken)).Error.Value);
        }

        Assert.Equal(0, unexpectedStarts);
    }

    [Fact]
    public async Task InlineFailureStopsAdmissionDuringCleanup()
    {
        var unexpectedStarts = 0;
        var first = new Leaf<int>(_ => new(Error(new object())));
        var later = new Leaf<int>(_ => new(Ok(++unexpectedStarts)));
        var cleanup = WhenAll(first, later, later).Map((_, _, _) => default(Unit));

        var fault = await Record.ExceptionAsync(() =>
            TestExecutor
                .ExecuteAsync(Ok(1).Finally(cleanup), cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.NotNull(fault);
        Assert.Equal("FOAM906", fault.Data["foam.code"]);
        Assert.Equal(0, unexpectedStarts);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OwnCancellationDependsOnWhenTheWrapperObservesIt(bool delayDelivery, bool useCompiledSite)
    {
        var delivery = new DelayedDelivery();
        using var independent = new CancellationTokenSource();
        independent.Cancel();
        var own = new OperationCanceledException(independent.Token);
        var releaseSecond = Gate();
        var cancelRequested = Gate();
        var failure = new object();
        CancellationToken groupToken = default;
        var first = new Leaf<int>(context =>
        {
            groupToken = context.CancellationToken;
            return delivery.Pending;
        });
        var second = new Leaf<int>(async _ =>
        {
            await releaseSecond.Task;
            return Error(failure);
        });
        var run = (
            useCompiledSite
                ? StepRuntime.Default.RunWhenAllAsync<PairSite, int, int>(new(first, second), default)
                : TestExecutor.ExecuteAsync(
                    WhenAll(first, second),
                    cancellationToken: TestContext.Current.CancellationToken)).AsTask();
        using var registration = groupToken.Register(cancelRequested.SetResult);
        delivery.Publish(own);
        Assert.True(delivery.Pending.IsCanceled);
        Assert.False(groupToken.IsCancellationRequested);

        if (delayDelivery)
        {
            releaseSecond.SetResult();
            await cancelRequested.Task.WaitAsync(s_limit, TestContext.Current.CancellationToken);
            Assert.False(run.IsCompleted);
            delivery.Deliver();
            Assert.Same(failure, (await run.WaitAsync(s_limit, TestContext.Current.CancellationToken)).Error.Value);
        }
        else
        {
            delivery.Deliver();
            await cancelRequested.Task.WaitAsync(s_limit, TestContext.Current.CancellationToken);
            Assert.False(run.IsCompleted);
            releaseSecond.SetResult();
            Assert.Same(
                own,
                await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    run.WaitAsync(s_limit, TestContext.Current.CancellationToken)
                ));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ChoosesByCategoryThenWrittenOrderNotByArrival(bool firstThrows, bool thirdThrows)
    {
        var releaseFirst = Gate();
        var releaseSecond = Gate();
        var releaseThird = Gate();
        var cancelRequested = Gate();
        var firstFailure = new object();
        var secondFailure = new object();
        var firstFault = new InvalidOperationException("first");
        var thirdFault = new InvalidOperationException("third");
        using var caller = new CancellationTokenSource();
        CancellationToken groupToken = default;
        var first = new Leaf<int>(async context =>
        {
            groupToken = context.CancellationToken;
            await releaseFirst.Task;
            return firstThrows ? throw firstFault : Error(firstFailure);
        });
        var second = new Leaf<string>(async _ =>
        {
            await releaseSecond.Task;
            return Error(secondFailure);
        });
        var third = new Leaf<long>(async _ =>
        {
            await releaseThird.Task;
            return firstThrows || thirdThrows ? throw thirdFault : Ok(3L);
        });
        var run = TestExecutor.ExecuteAsync(WhenAll(first, second, third), cancellationToken: caller.Token).AsTask();
        using var registration = groupToken.Register(cancelRequested.SetResult);
        if (firstThrows)
        {
            // Let the third branch's exception request cancellation before the first is released.
            releaseThird.SetResult();
        }
        else
        {
            releaseSecond.SetResult();
        }

        await cancelRequested.Task.WaitAsync(s_limit, TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);
        caller.Cancel();
        releaseFirst.TrySetResult();
        releaseSecond.TrySetResult();
        releaseThird.TrySetResult();

        if (firstThrows || thirdThrows)
        {
            Assert.Same(
                firstThrows ? firstFault : thirdFault,
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    run.WaitAsync(s_limit, TestContext.Current.CancellationToken)
                ));
        }
        else
        {
            Assert.Same(
                firstFailure,
                (await run.WaitAsync(s_limit, TestContext.Current.CancellationToken)).Error.Value);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallerCancellationBeatsTupleAndUsesCallerToken(bool branchesThrow)
    {
        using var caller = new CancellationTokenSource();
        var release = Gate();
        CancellationToken inner = default;
        var branch = new Leaf<int>(async context =>
        {
            inner = context.CancellationToken;
            Assert.Equal(inner, context.GetScoped<CancellationToken>());
            await release.Task;
            if (branchesThrow)
            {
                inner.ThrowIfCancellationRequested();
            }

            return Ok(7);
        });
        var run = TestExecutor.ExecuteAsync(WhenAll(branch, branch), cancellationToken: caller.Token).AsTask();
        Assert.True(inner.CanBeCanceled);
        Assert.NotEqual(caller.Token, inner);
        caller.Cancel();
        Assert.True(inner.IsCancellationRequested);
        Assert.False(run.IsCompleted);
        release.SetResult();

        var fault = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            run.WaitAsync(s_limit, TestContext.Current.CancellationToken)
        );
        Assert.Equal(caller.Token, fault.CancellationToken);
    }

    [Fact]
    public async Task PreCancelledCallerStartsNoBranches()
    {
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        var branch = new Leaf<int>(_ => throw new InvalidOperationException("not admitted"));
        var fault = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TestExecutor.ExecuteAsync(WhenAll(branch, branch), cancellationToken: caller.Token).AsTask()
        );
        Assert.Equal(caller.Token, fault.CancellationToken);
    }

    [Fact]
    public async Task JoinsNestedBranchCleanupAfterCancellingItsBody()
    {
        var releaseFailure = Gate();
        var cleanupEntered = Gate();
        var releaseCleanup = Gate();
        var never = Gate();
        var failure = new object();
        var body = new Leaf<int>(async context =>
        {
            await never.Task.WaitAsync(context.CancellationToken);
            return Ok(1);
        });
        var cleanup = new Leaf<Unit>(async context =>
        {
            Assert.Equal(CancellationToken.None, context.CancellationToken);
            Assert.Equal(CancellationToken.None, context.GetScoped<CancellationToken>());
            cleanupEntered.SetResult();
            await releaseCleanup.Task;
            return Ok();
        });
        var failing = new Leaf<int>(async _ =>
        {
            await releaseFailure.Task;
            return Error(failure);
        });
        var run = TestExecutor
            .ExecuteAsync(
                WhenAll(WhenAll(body.Finally(cleanup), body), failing),
                cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        releaseFailure.SetResult();
        await cleanupEntered.Task.WaitAsync(s_limit, TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);
        releaseCleanup.SetResult();

        Assert.Same(failure, (await run.WaitAsync(s_limit, TestContext.Current.CancellationToken)).Error.Value);
    }

    [Fact]
    public async Task FailureDuringDeferredCleanupDoesNotCancelTheOtherBranch()
    {
        var release = Gate();
        var releaseFailure = Gate();
        var siblingStarted = Gate();
        CancellationToken cleanupToken = new(true);
        CancellationToken scopedToken = new(true);
        var siblingEnded = false;
        var sibling = new Leaf<int>(async context =>
        {
            cleanupToken = context.CancellationToken;
            scopedToken = context.GetScoped<CancellationToken>();
            siblingStarted.SetResult();
            await release.Task;
            siblingEnded = true;
            return Ok(1);
        });
        var failed = new Leaf<int>(async _ =>
        {
            await releaseFailure.Task;
            return Error("cleanup");
        });
        var run = TestExecutor
            .ExecuteAsync(
                Ok(1).Finally(WhenAll(failed, sibling).Map(static (_, _) => default(Unit))),
                cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        await siblingStarted.Task.WaitAsync(s_limit, TestContext.Current.CancellationToken);
        releaseFailure.SetResult();
        Assert.False(run.IsCompleted);
        release.SetResult();

        var fault = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            run.WaitAsync(s_limit, TestContext.Current.CancellationToken)
        );
        Assert.Equal("FOAM906", fault.Data["foam.code"]);
        Assert.Equal((CancellationToken.None, CancellationToken.None), (cleanupToken, scopedToken));
        Assert.True(siblingEnded);
    }

    [Fact]
    public async Task ThrowingCancellationCallbackBelongsToTheFailingBranch()
    {
        var throwEarlier = Gate();
        var failLater = Gate();
        var notified = Gate();
        var callbackFault = new ArgumentException("callback");
        var earlierFault = new InvalidOperationException("earlier");
        CancellationToken inner = default;
        var earlier = new Leaf<int>(async context =>
        {
            inner = context.CancellationToken;
            await throwEarlier.Task;
            throw earlierFault;
        });
        var later = new Leaf<int>(async _ =>
        {
            await failLater.Task;
            return Error("later");
        });
        var run = TestExecutor
            .ExecuteAsync(WhenAll(earlier, later), cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        using var registration = inner.Register(() =>
        {
            notified.SetResult();
            throw callbackFault;
        });
        failLater.SetResult();
        await notified.Task.WaitAsync(s_limit, TestContext.Current.CancellationToken);
        throwEarlier.SetResult();
        Assert.Same(
            earlierFault,
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                run.WaitAsync(s_limit, TestContext.Current.CancellationToken)
            ));
    }

    [Fact]
    public async Task CancellationCallbackExceptionOutranksItsBranchFailure()
    {
        var fail = Gate();
        var notified = Gate();
        var callbackFault = new ArgumentException("callback");
        var sibling = new Leaf<int>(async context =>
        {
            using var registration = context.CancellationToken.Register(() =>
            {
                notified.SetResult();
                throw callbackFault;
            });
            await notified.Task;
            return Ok(1);
        });
        var failed = new Leaf<int>(async _ =>
        {
            await fail.Task;
            return Error("fail");
        });
        var run = TestExecutor
            .ExecuteAsync(WhenAll(sibling, failed), cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        fail.SetResult();

        var thrown = await Assert.ThrowsAsync<AggregateException>(() =>
            run.WaitAsync(s_limit, TestContext.Current.CancellationToken)
        );
        Assert.Same(callbackFault, Assert.Single(thrown.InnerExceptions));
    }

    [Fact]
    public async Task CopiesRootAndAmbientStateAcrossSuspension()
    {
        var ambient = new AsyncLocal<string?> { Value = "caller" };
        var release = Gate();
        var token = PlanNode.Parameter<Unit>("gate");
        var values = PlanNode.Parameter<(int, int)>("values");
        var node = PlanNode.Then(
            PlanNode.WhenAll(Branch(10, "first"), Branch(20, "second")),
            PlanNode.Lambda(
                values,
                PlanNode.Ok<MutableRoot, (int, int)>(
                    (ref root, scope) =>
                    {
                        Assert.Equal(7, root.Value);
                        Assert.Equal("caller", ambient.Value);
                        return scope.Get(values);
                    },
                    parametersRead: [values])));
        var run = PlanNode.RunAsync(node, new MutableRoot(7)).AsTask();
        Assert.Equal("caller", ambient.Value);
        release.SetResult();

        Assert.Equal((10, 20), (await run.WaitAsync(s_limit, TestContext.Current.CancellationToken)).Value);
        Assert.Equal("caller", ambient.Value);

        PlanNode<MutableRoot, int> Branch(int value, string expected)
            => PlanNode.Then(
                PlanNode.CallAsync<MutableRoot, Leaf<Unit>, Unit>(
                    (ref root, _) =>
                    {
                        Assert.Equal(7, root.Value);
                        Assert.Equal("caller", ambient.Value);
                        root.Value = value;
                        ambient.Value = expected;
                        return new(async _ =>
                        {
                            await release.Task;
                            return Ok();
                        });
                    }),
                PlanNode.Lambda(
                    token,
                    PlanNode.Ok<MutableRoot, int>(
                        (ref root, _) =>
                        {
                            Assert.Equal(expected, ambient.Value);
                            ambient.Value += ".done";
                            return root.Value;
                        })));
    }

    [Fact]
    public void NodeIsAsyncEvenWithConstantBranches()
    {
        var node = PlanNode.WhenAll(PlanNode.Ok<Unit, int>(1), PlanNode.Ok<Unit, string>("two"));

        Assert.False(node.IsSynchronous);
        Assert.Equal(PlanNodeType.WhenAll, node.NodeType);
    }

    [Fact]
    public async Task DestructuredOperatorsComposeHeterogeneousTuples()
    {
        var observed = "";
        var pair = WhenAll(Ok(1), Ok("b"));
        var triple = WhenAll(Ok(1), Ok("b"), Ok(3L));
        var quad = WhenAll(Ok(1), Ok("b"), Ok(3L), Ok(true));

        Assert.Equal(
            "1b",
            (
                await TestExecutor.ExecuteAsync(
                    pair.Map(static (a, b) => $"{a}{b}"),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(
            "1b",
            (
                await TestExecutor.ExecuteAsync(
                    pair.Then(static (a, b) => Ok($"{a}{b}")),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(
            (1, "b"),
            (
                await TestExecutor.ExecuteAsync(
                    pair.Do((a, b) => Note($"{a}{b}")),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal("1b", observed);
        Assert.Equal(
            "1b3",
            (
                await TestExecutor.ExecuteAsync(
                    triple.Map(static (a, b, c) => $"{a}{b}{c}"),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(
            "1b3",
            (
                await TestExecutor.ExecuteAsync(
                    triple.Then(static (a, b, c) => Ok($"{a}{b}{c}")),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(
            (1, "b", 3L),
            (
                await TestExecutor.ExecuteAsync(
                    triple.Do((a, b, c) => Note($"{a}{b}{c}")),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal("1b3", observed);
        Assert.Equal(
            "1b3True",
            (
                await TestExecutor.ExecuteAsync(
                    quad.Map(static (a, b, c, d) => $"{a}{b}{c}{d}"),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(
            "1b3True",
            (
                await TestExecutor.ExecuteAsync(
                    quad.Then(static (a, b, c, d) => Ok($"{a}{b}{c}{d}")),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(
            (1, "b", 3L, true),
            (
                await TestExecutor.ExecuteAsync(
                    quad.Do((a, b, c, d) => Note($"{a}{b}{c}{d}")),
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal("1b3True", observed);

        Leaf<Unit> Note(string text)
            => new(_ =>
            {
                observed = text;
                return new(Ok());
            });
    }

    private record struct MutableRoot(int Value);

    private sealed record Leaf<T>(Func<StepContext, ValueTask<Result<T>>> Body) : IStep<T>
    {
        private static readonly Plan<Leaf<T>, T> s_plan = new(
            PlanNode.LeafAsync<Leaf<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private ValueTask<Result<T>> Execute(StepContext context) => Body(context);
    }

    private readonly record struct PairSite(IStep<int> Left, IStep<int> Right) : IAsyncWhenAllOperations<int, int>
    {
        public ValueTask<Result<int>> First(StepContext context) => context.InvokeAsync(Left);

        public ValueTask<Result<int>> Second(StepContext context) => context.InvokeAsync(Right);
    }

    private sealed class DelayedDelivery : IValueTaskSource<Result<int>>
    {
        private readonly TaskCompletionSource _delivery = Gate();
        private ManualResetValueTaskSourceCore<Result<int>> _completion = new()
        {
            RunContinuationsAsynchronously = true
        };

        public ValueTask<Result<int>> Pending => new(this, _completion.Version);

        public void Publish(OperationCanceledException exception) => _completion.SetException(exception);

        public void Deliver() => _delivery.SetResult();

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

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
