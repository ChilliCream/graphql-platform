using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using static Foam.Flow;

namespace Foam.Tests;

[CollectionDefinition(nameof(ParallelForEachTests), DisableParallelization = true)]
public sealed class ParallelForEachTestCollection;

// Not in parallel with other tests: one case measures the live memory of the process.
[Collection(nameof(ParallelForEachTests))]
public sealed class ParallelForEachTests
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    public enum Exit
    {
        Success,
        Failure,
        Exception,
        Cancellation
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PullTheNextItemOnlyWhenASlotIsFree_When_TheLimitIsReached(bool fromPlan)
    {
        // arrange
        var thread = Environment.CurrentManagedThreadId;
        var exhausted = Gate();
        var source = new Source(3)
        {
            Moving = index =>
            {
                if (index == 3)
                {
                    exhausted.SetResult();
                }
            }
        };
        var items = new GatedItems(3);
        var threads = new ConcurrentDictionary<int, int>();

        // act
        var run = Start(
            fromPlan,
            source,
            item =>
            {
                threads[item] = Environment.CurrentManagedThreadId;
                return items.Step(item);
            },
            2);
        var pulledAtTheLimit = source.Pulled;
        var startedAtTheLimit = items.Started;
        items.Release(1);
        await items.Entered(2);
        items.Release(2);
        await Bounded(exhausted.Task);
        var pendingOnTheFirstItem = !run.IsCompleted;
        items.Release(0);
        var result = await Bounded(run);

        // assert
        Assert.Equal(2, pulledAtTheLimit);
        Assert.Equal([0, 1], startedAtTheLimit);
        Assert.Equal(thread, threads[0]);
        Assert.Equal(thread, threads[1]);
        Assert.True(pendingOnTheFirstItem);
        Assert.Equal([0, 10, 20], result.Value);
        Assert.Equal((1, 1), (source.Enumerators, source.Disposals));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnResultsInSourceOrder_When_ItemsEndInReverse(bool fromPlan)
    {
        // arrange
        var releases = new[] { Gate(), Gate(), Gate() };
        var ends = new[] { Gate(), Gate(), Gate() };
        var ended = new ConcurrentQueue<int>();

        // act
        var run =
            Start<int, int>(
                fromPlan,
                new Source(3),
                item => new Leaf<int>(async _ =>
                {
                    await releases[item].Task;
                    ended.Enqueue(item);
                    ends[item].SetResult();
                    return Ok(item);
                }),
                3);
        for (var item = 2; item >= 0; item--)
        {
            releases[item].SetResult();
            await Bounded(ends[item].Task);
        }

        var result = await Bounded(run);

        // assert
        Assert.Equal([2, 1, 0], ended);
        Assert.Equal([0, 1, 2], result.Value);
    }

    [Theory]
    [InlineData(false, Exit.Failure)]
    [InlineData(false, Exit.Exception)]
    [InlineData(false, Exit.Cancellation)]
    [InlineData(true, Exit.Failure)]
    [InlineData(true, Exit.Exception)]
    [InlineData(true, Exit.Cancellation)]
    public async Task Run_Should_NotAdvanceTheSource_When_ASuspendedItemStopsTheLoop(bool fromPlan, Exit exit)
    {
        // arrange
        var source = new Source(4);
        var items = new GatedItems(2);
        using var caller = new CancellationTokenSource();
        if (exit == Exit.Failure)
        {
            items.Ends(0, () => Error(new object()));
        }
        else if (exit == Exit.Exception)
        {
            items.Ends(0, () => throw new InvalidOperationException("item"));
        }

        // act
        var run = Start(fromPlan, source, items.Step, 2, caller.Token);
        if (exit == Exit.Cancellation)
        {
            await caller.CancelAsync();
        }

        items.Release(0);
        // Were the second item to end first, its slot would rightly be filled.
        await items.LoopCanceled();
        items.Release(1);
        await Record.ExceptionAsync(() => Bounded(run));

        // assert
        Assert.Equal((2, 1), (source.Pulled, source.Disposals));
        Assert.Equal([0, 1], items.Started);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_NeverEnterTheSourceTwiceAtOnce_When_ItemsEndOnOtherThreads(bool fromPlan)
    {
        // arrange
        var source = new Source(2000) { Moving = static _ => Thread.SpinWait(50) };
        var running = 0;
        var most = 0;
        var gate = new Lock();

        // act
        var result = await Bounded(
            Start(
                fromPlan,
                source,
                item => new Leaf<int>(async _ =>
                {
                    lock (gate)
                    {
                        most = Math.Max(most, ++running);
                    }

                    await Task.Yield();
                    lock (gate)
                    {
                        running--;
                    }

                    return Ok(item);
                }),
                8));

        // assert
        Assert.False(source.Reentered);
        Assert.InRange(most, 1, 8);
        Assert.Equal(Enumerable.Range(0, 2000), result.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_EndEachItemBeforeTheNextStarts_When_NoItemSuspends(bool fromPlan)
    {
        // arrange
        var log = new List<string>();

        // act
        var result = await Bounded(
            Start(
                fromPlan,
                new Source(3) { Moving = index => log.Add($"pull {index}") },
                item =>
                {
                    log.Add($"start {item}");
                    return Note(log, $"end {item}");
                },
                8));

        // assert
        Assert.True(result.IsOk);
        Assert.Equal(
            ["pull 0", "start 0", "end 0", "pull 1", "start 1", "end 1", "pull 2", "start 2", "end 2", "pull 3"],
            log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnTheFirstExceptionInSourceOrder_When_ALaterItemThrowsFirst(bool fromPlan)
    {
        // arrange
        var first = new InvalidOperationException("first");
        var items = new GatedItems(3);
        items.Ends(0, () => throw first);
        items.Ends(1, () => throw new InvalidOperationException("second"));

        // act
        var run = Start(fromPlan, new Source(3), items.Step, 3);
        items.Release(1);
        await items.LoopCanceled();
        items.Release(2);
        items.Release(0);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        // assert
        Assert.Same(first, thrown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnTheFirstFailureInSourceOrder_When_ALaterItemFailsFirst(bool fromPlan)
    {
        // arrange
        var first = new object();
        var items = new GatedItems(3);
        items.Ends(1, () => Error(first));
        items.Ends(2, () => Error(new object()));

        // act
        var run = Start(fromPlan, new Source(3), items.Step, 3);
        items.Release(2);
        await items.LoopCanceled();
        items.Release(1);
        items.Release(0);
        var result = await Bounded(run);

        // assert
        Assert.Same(first, result.Error.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ThrowTheCallbackFault_When_CancelingTheOtherItemsThrows(bool fromPlan)
    {
        // arrange
        var fault = new InvalidOperationException("callback");
        var release = Gate();
        var canceled = Gate();

        // act
        var run =
            Start<int, int>(
                fromPlan,
                new Source(2),
                item => new Leaf<int>(async context =>
                {
                    if (item == 1)
                    {
                        await release.Task;
                        return Error(new object());
                    }

                    using var registration = context.CancellationToken.Register(() =>
                    {
                        canceled.SetResult();
                        throw fault;
                    });
                    await canceled.Task;
                    return Ok(item);
                }),
                2);
        release.SetResult();
        var thrown = await Assert.ThrowsAsync<AggregateException>(() => Bounded(run));

        // assert
        Assert.Same(fault, Assert.Single(thrown.InnerExceptions));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PreferTheException_When_AnEarlierItemFailsAndTheCallerCancels(bool fromPlan)
    {
        // arrange
        var fault = new InvalidOperationException("later");
        var items = new GatedItems(2);
        items.Ends(0, () => Error(new object()));
        items.Ends(1, () => throw fault);
        using var caller = new CancellationTokenSource();

        // act
        var run = Start(fromPlan, new Source(2), items.Step, 2, caller.Token);
        items.Release(0);
        await items.LoopCanceled();
        await caller.CancelAsync();
        items.Release(1);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        // assert
        Assert.Same(fault, thrown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PreferTheFailure_When_TheCallerCancels(bool fromPlan)
    {
        // arrange
        var failure = new object();
        var items = new GatedItems(2);
        items.Ends(1, () => Error(failure));
        using var caller = new CancellationTokenSource();

        // act
        var run = Start(fromPlan, new Source(2), items.Step, 2, caller.Token);
        await caller.CancelAsync();
        items.Release(0);
        items.Release(1);
        var result = await Bounded(run);

        // assert
        Assert.Same(failure, result.Error.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ThrowWithTheCallerToken_When_TheCallerCancelsAndAllItemsSucceed(bool fromPlan)
    {
        // arrange
        var items = new GatedItems(2);
        using var caller = new CancellationTokenSource();

        // act
        var run = Start(fromPlan, new Source(2), items.Step, 2, caller.Token);
        await caller.CancelAsync();
        items.Release(0);
        items.Release(1);
        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bounded(run));

        // assert
        Assert.Equal(caller.Token, thrown.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PropagateTheItemCancellation_When_TheLoopIsNotCanceled(bool fromPlan)
    {
        // arrange
        var own = new OperationCanceledException("own");

        // act
        var run = Start<int, int>(fromPlan, new Source(2), _ => new Leaf<int>(_ => throw own), 1);
        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bounded(run));

        // assert
        Assert.Same(own, thrown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_NotReadTheSource_When_TheCallerHasAlreadyCanceled(bool fromPlan)
    {
        // arrange
        var source = new Source(1);
        using var caller = new CancellationTokenSource();
        await caller.CancelAsync();

        // act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Bounded(Start<int, int>(fromPlan, source, static item => Ok(item), 2, caller.Token))
        );

        // assert
        Assert.Equal(0, source.Enumerators);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_StartNoItem_When_GetEnumeratorThrows(bool fromPlan)
    {
        // arrange
        var fault = new InvalidOperationException("source");
        var started = 0;

        // act
        var run =
            Start<int, int>(
                fromPlan,
                new Source(2) { Enumerating = () => throw fault },
                item =>
                {
                    started++;
                    return Ok(item);
                },
                2);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        // assert
        Assert.Same(fault, thrown);
        Assert.Equal(0, started);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Run_Should_EndTheRunningItemsFirst_When_TheSourceThrows(bool fromPlan, bool fromCurrent)
    {
        // arrange
        var fault = new InvalidOperationException("source");
        var log = new ConcurrentQueue<string>();
        var cleanup = Gate();
        var cleaningUp = Gate();
        var source = new Source(5) { Disposing = () => log.Enqueue("dispose") };
        Action<int> throwAtTheThirdItem = index =>
        {
            if (index == 2)
            {
                throw fault;
            }
        };
        if (fromCurrent)
        {
            source.Reading = throwAtTheThirdItem;
        }
        else
        {
            source.Moving = throwAtTheThirdItem;
        }

        // act
        var run =
            Start<int, int>(
                fromPlan,
                source,
                item => new Leaf<int>(async context =>
                {
                    try
                    {
                        await Task.Delay(Timeout.Infinite, context.CancellationToken);
                        return Ok(item);
                    }
                    finally
                    {
                        cleaningUp.TrySetResult();
                        await cleanup.Task;
                        log.Enqueue("item");
                    }
                }),
                4);
        await Bounded(cleaningUp.Task);
        var pendingOnCleanup = !run.IsCompleted;
        cleanup.SetResult();
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        // assert
        Assert.Same(fault, thrown);
        Assert.True(pendingOnCleanup);
        Assert.Equal(["item", "item", "dispose"], log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PreferTheItemException_When_TheSourceThrowsLater(bool fromPlan)
    {
        // arrange
        var fault = new InvalidOperationException("item");
        var items = new GatedItems(1);
        items.Ends(0, () => throw fault);
        var source = new Source(3)
        {
            Moving = index =>
            {
                if (index == 1)
                {
                    throw new InvalidOperationException("source");
                }
            }
        };

        // act
        var run = Start(fromPlan, source, items.Step, 2);
        items.Release(0);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        // assert
        Assert.Same(fault, thrown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnTheFailure_When_TheSourceThrowsCancellationAfterIt(bool fromPlan)
    {
        // arrange
        var failure = new object();
        var items = new GatedItems(1);
        items.Ends(0, () => Error(failure));
        var source = new Source(3)
        {
            Moving = index =>
            {
                if (index == 1)
                {
                    items.Release(0);
                    Assert.True(items.LoopToken.WaitHandle.WaitOne(s_limit));
                    items.LoopToken.ThrowIfCancellationRequested();
                }
            }
        };

        // act
        var result = await Bounded(Start(fromPlan, source, items.Step, 2));

        // assert
        Assert.Same(failure, result.Error.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ThrowTheBodyException_When_CreatingAStepThrows(bool fromPlan)
    {
        // arrange
        var fault = new InvalidOperationException("body");
        var source = new Source(4);
        var items = new GatedItems(1);

        // act
        var run = Start(fromPlan, source, item => item == 0 ? items.Step(item) : throw fault, 2);
        await items.LoopCanceled();
        items.Release(0);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        // assert
        Assert.Same(fault, thrown);
        Assert.Equal(2, source.Pulled);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Run_Should_StartNothingMore_When_AnItemEndsBadlyInline(bool fromPlan, bool throws)
    {
        // arrange
        var fault = new InvalidOperationException("inline");
        var failure = new object();
        var source = new Source(4);
        var started = 0;

        // act
        var run =
            Start<int, int>(
                fromPlan,
                source,
                _ => new Leaf<int>(_ =>
                {
                    started++;
                    return throws ? throw fault : new(Error(failure));
                }),
                4);
        var exception = await Record.ExceptionAsync(() => Bounded(run));

        // assert
        Assert.Equal((1, 1, 1), (started, source.Pulled, source.Disposals));
        if (throws)
        {
            Assert.Same(fault, exception);
        }
        else
        {
            Assert.Same(failure, (await run).Error.Value);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_CreateNoBody_When_AnItemFailsWhileTheSourceProducesTheNext(bool fromPlan)
    {
        // arrange
        var failure = new object();
        var items = new GatedItems(1);
        items.Ends(0, () => Error(failure));
        var created = new List<int>();
        var source = new Source(3)
        {
            Moving = index =>
            {
                if (index == 1)
                {
                    items.Release(0);
                    Assert.True(items.LoopToken.WaitHandle.WaitOne(s_limit));
                }
            }
        };

        // act
        var result = await Bounded(
            Start(
                fromPlan,
                source,
                item =>
                {
                    created.Add(item);
                    return items.Step(item);
                },
                2));

        // assert
        Assert.Same(failure, result.Error.Value);
        Assert.Equal([0], created);
        Assert.Equal(2, source.Pulled);
    }

    [Theory]
    [InlineData(false, Exit.Success)]
    [InlineData(false, Exit.Failure)]
    [InlineData(false, Exit.Exception)]
    [InlineData(false, Exit.Cancellation)]
    [InlineData(true, Exit.Success)]
    [InlineData(true, Exit.Failure)]
    [InlineData(true, Exit.Exception)]
    [InlineData(true, Exit.Cancellation)]
    public async Task Run_Should_DisposeTheEnumeratorLast_When_TheLoopEnds(bool fromPlan, Exit exit)
    {
        // arrange
        var log = new ConcurrentQueue<string>();
        var release = Gate();
        var cleanup = Gate();
        var cleaningUp = Gate();
        var source = new Source(2) { Disposing = () => log.Enqueue("dispose") };
        using var caller = new CancellationTokenSource();

        // act
        var run =
            Start<int, int>(
                fromPlan,
                source,
                item => new Leaf<int>(async context =>
                {
                    if (item == 0)
                    {
                        try
                        {
                            await release.Task.WaitAsync(context.CancellationToken);
                            return Ok(item);
                        }
                        finally
                        {
                            cleaningUp.TrySetResult();
                            await cleanup.Task;
                            log.Enqueue("item");
                        }
                    }

                    await release.Task;
                    return exit switch
                    {
                        Exit.Failure => Error(new object()),
                        Exit.Exception => throw new InvalidOperationException("item"),
                        _ => Ok(item)
                    };
                }),
                2,
                caller.Token);
        if (exit == Exit.Cancellation)
        {
            await caller.CancelAsync();
        }

        release.SetResult();
        await Bounded(cleaningUp.Task);
        var disposedBeforeCleanupEnded = source.Disposals;
        cleanup.SetResult();
        await Record.ExceptionAsync(() => Bounded(run));

        // assert
        Assert.Equal(0, disposedBeforeCleanupEnded);
        Assert.Equal(["item", "dispose"], log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PropagateTheDisposeException_When_TheEnumeratorThrowsOnDispose(bool fromPlan)
    {
        // arrange
        var fault = new InvalidOperationException("dispose");

        // act
        var run =
            Start<int, int>(fromPlan, new Source(2) { Disposing = () => throw fault }, static item => Ok(item), 2);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        // assert
        Assert.Same(fault, thrown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_GiveEveryItemTheLoopToken_When_TheItemReadsItsContext(bool fromPlan)
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var tokens = new List<(CancellationToken Token, CancellationToken Scoped)>();

        // act
        var result = await Bounded(
            Start<int, int>(
                fromPlan,
                new Source(2),
                item => new Leaf<int>(context =>
                {
                    tokens.Add((context.CancellationToken, context.GetScoped<CancellationToken>()));
                    return new(Ok(item));
                }),
                2,
                caller.Token));

        // assert
        Assert.True(result.IsOk);
        Assert.Equal(2, tokens.Count);
        Assert.All(
            tokens,
            seen =>
            {
                Assert.True(seen.Token.CanBeCanceled);
                Assert.NotEqual(caller.Token, seen.Token);
                Assert.Equal(seen.Token, seen.Scoped);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_KeepItemsRunningAndStartNoNewOne_When_AnItemThrowsInCleanup(bool fromPlan)
    {
        // arrange
        var fault = new InvalidOperationException("cleanup");
        var source = new Source(4);
        var release = Gate();
        var tokens = new List<CancellationToken>();
        var completed = false;
        Func<int, IStep<int>> body = item => new Leaf<int>(async context =>
        {
            tokens.Add(context.CancellationToken);
            if (item == 1)
            {
                throw fault;
            }

            await release.Task.WaitAsync(context.CancellationToken);
            completed = true;
            return Ok(item);
        });

        // act
        var run = StartAsCleanup(fromPlan, source, body, 2);
        var pendingOnTheFirstItem = !run.IsCompleted;
        release.SetResult();
        var thrown = await Record.ExceptionAsync(() => Bounded(run));

        // assert
        Assert.True(pendingOnTheFirstItem);
        Assert.True(completed);
        Assert.Contains("cleanup", thrown!.ToString());
        Assert.Equal(2, source.Pulled);
        Assert.All(tokens, token => Assert.False(token.CanBeCanceled));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_CreateNoBody_When_AnItemFailsInCleanupWhileTheSourceProducesTheNext(bool fromPlan)
    {
        // arrange
        // No token signals in cleanup. Without RunContinuationsAsynchronously the first item ends inside
        // SetResult, so the loop has recorded its failure before MoveNext returns.
        var failing = new TaskCompletionSource<Result<int>>();
        var created = new List<int>();
        var source = new Source(3)
        {
            Moving = index =>
            {
                if (index == 1)
                {
                    failing.SetResult(Error(new object()));
                }
            }
        };
        Func<int, IStep<int>> body = item =>
        {
            created.Add(item);
            return new Leaf<int>(_ => item == 0 ? new(failing.Task) : new(Ok(item)));
        };

        // act
        // On a pool thread there is no synchronization context that would queue the end of the item instead.
        var run = Task.Run(() => StartAsCleanup(fromPlan, source, body, 2), TestContext.Current.CancellationToken);
        await Record.ExceptionAsync(() => Bounded(run));

        // assert
        Assert.Equal([0], created);
        Assert.Equal(2, source.Pulled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_RunEveryItem_When_TheCallerCanceledBeforeCleanup(bool fromPlan)
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var started = new List<int>();

        // act
        var run = StartAsCleanup(
            fromPlan,
            new Source(3),
            item => new Leaf<int>(context =>
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                started.Add(item);
                return new(Ok(item));
            }),
            2,
            caller);
        await Record.ExceptionAsync(() => Bounded(run));

        // assert
        Assert.Equal([0, 1, 2], started);
    }

    [Fact]
    public async Task Run_Should_IsolateAmbientState_When_TheFluentBodyChangesIt()
    {
        // arrange
        var ambient = new AsyncLocal<string> { Value = "caller" };
        var seen = new ConcurrentQueue<(int Item, string? AtStart, string? AfterResume)>();

        // act
        var step = Flow.ParallelForEach(
            Enumerable.Range(0, 6),
            item => new Leaf<int>(async _ =>
            {
                var atStart = ambient.Value;
                ambient.Value = $"item {item}";
                await Task.Yield();
                seen.Enqueue((item, atStart, ambient.Value));
                return Ok(item);
            }),
            2);
        var result = await TestExecutor
            .ExecuteAsync(
                step.Then(_ => new Leaf<string?>(_ => new(Ok((string?)ambient.Value)))),
                cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(s_limit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("caller", result.Value);
        Assert.Equal("caller", ambient.Value);
        Assert.Equal(6, seen.Count);
        Assert.All(seen, entry => Assert.Equal(("caller", $"item {entry.Item}"), (entry.AtStart, entry.AfterResume)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_IsolateAmbientState_When_ItemsNeverSuspend(bool fromPlan)
    {
        // arrange
        var ambient = new AsyncLocal<int> { Value = -1 };
        var seen = new List<int>();

        // act
        var run =
            Start<int, int>(
                fromPlan,
                new Source(3),
                item =>
                {
                    seen.Add(ambient.Value);
                    ambient.Value = item;
                    return Ok(item);
                },
                2);
        await Bounded(run);

        // assert
        Assert.Equal([-1, -1, -1], seen);
        Assert.Equal(-1, ambient.Value);
    }

    [Fact]
    public void Node_Should_NotBeSynchronous_When_ItsBodyIs()
    {
        // act
        var plan = new Plan<Root<int>, ImmutableArray<int>>(Loop<Root<int>, int, int>([1], static item => Ok(item), 2));

        // assert
        Assert.False(plan.Root.IsSynchronous);
        Assert.Equal(PlanNodeType.ParallelForEach, plan.Root.NodeType);
    }

    [Fact]
    public async Task Run_Should_GiveEveryItemItsOwnRoot_When_ThePlanBodyChangesIt()
    {
        // arrange
        var ambient = new AsyncLocal<int> { Value = -1 };
        var seen = new ConcurrentQueue<(int Root, int Ambient)>();
        var item = PlanNode.Parameter<int>("item");
        var results = PlanNode.Parameter<ImmutableArray<int>>("results");
        var loop = PlanNode.ParallelForEach(
            PlanNode.Ok<MutableRoot, IEnumerable<int>>(Enumerable.Range(0, 6)),
            PlanNode.Lambda(
                item,
                PlanNode.CallAsync<MutableRoot, Leaf<int>, int>(
                    (ref root, scope) =>
                    {
                        var value = scope.Get(item);
                        seen.Enqueue((root.Value, ambient.Value));
                        root.Value = value;
                        ambient.Value = value;
                        return new(async _ =>
                        {
                            await Task.Yield();
                            return Ok(ambient.Value);
                        });
                    },
                    [item])),
            PlanNode.Ok<MutableRoot, int>(2));
        var plan = new Plan<MutableRoot, ImmutableArray<int>>(
            PlanNode.Map(
                loop,
                PlanNode.Lambda(
                    results,
                    PlanNode.Ok<MutableRoot, ImmutableArray<int>>(
                        (ref root, scope) => scope.Get(results).Add(root.Value).Add(ambient.Value),
                        parametersRead: [results]))));

        // act
        var result = await Bounded(
            StepRuntime
                .Default.RunAsync(
                    plan,
                    new MutableRoot(7),
                    StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken))
                .AsTask());

        // assert
        Assert.Equal([0, 1, 2, 3, 4, 5, 7, -1], result.Value);
        Assert.All(seen, entry => Assert.Equal((7, -1), entry));
    }

    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(true, 1, 1)]
    [InlineData(false, int.MaxValue, 100)]
    [InlineData(true, int.MaxValue, 100)]
    public async Task Run_Should_OverlapUpToTheLimit_When_ItemsSuspend(bool fromPlan, int limit, int expected)
    {
        await AssertOverlap(fromPlan, limit, count: 100, expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_UseTheProcessorCount_When_TheLimitIsMinusOne(bool fromPlan)
    {
        await AssertOverlap(fromPlan, -1, count: Environment.ProcessorCount + 2, Environment.ProcessorCount);
    }

    [Fact]
    public async Task Run_Should_UseTheProcessorCount_When_TheLimitIsOmitted()
    {
        // arrange
        var items = new GatedItems(Environment.ProcessorCount + 2);

        // act
        var step = Flow.ParallelForEach(Enumerable.Range(0, Environment.ProcessorCount + 2), items.Step);
        var run = TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        var started = items.Started.Length;
        items.ReleaseAll();
        await Bounded(run);

        // assert
        Assert.Equal(Environment.ProcessorCount, started);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public void ParallelForEach_Should_ThrowWhenItIsCalled_When_TheLimitIsInvalid(int limit)
    {
        // act
        var values =
            Assert.Throws<ArgumentOutOfRangeException>(() => Flow.ParallelForEach([1], static item => Ok(item), limit));
        var actions =
            Assert.Throws<ArgumentOutOfRangeException>(() => Flow.ParallelForEach([1], static _ => Ok(), limit));

        // assert
        Assert.Equal("maxDegreeOfParallelism", values.ParamName);
        Assert.Equal("maxDegreeOfParallelism", actions.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public async Task Run_Should_ThrowBeforeReadingTheSource_When_ThePlanLimitIsInvalid(int limit)
    {
        // arrange
        var source = new Source(1);

        // act
        var run = Start<int, int>(fromPlan: true, source, static item => Ok(item), limit);
        var thrown = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Bounded(run));

        // assert
        Assert.Equal("maxDegreeOfParallelism", thrown.ParamName);
        Assert.Equal(0, source.Enumerators);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnAnInitializedEmptyArray_When_TheSourceIsEmpty(bool fromPlan)
    {
        // act
        var result = await Bounded(Start<int, int>(fromPlan, [], static item => Ok(item), 2));
        var unit = await Bounded(
            TestExecutor
                .ExecuteAsync(
                    Flow.ParallelForEach(Array.Empty<int>(), static _ => Ok()),
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());

        // assert
        Assert.False(result.Value.IsDefault);
        Assert.Empty(result.Value);
        Assert.Equal(default, unit.Value);
    }

    [Fact]
    public async Task ParallelForEach_Should_RejectTheSource_When_ItIsNull()
    {
        // act
        var fluent =
            Assert.Throws<ArgumentNullException>(() =>
                Flow.ParallelForEach((IEnumerable<int>)null!, static item => Ok(item))
            );
        var planned = await Assert.ThrowsAsync<ArgumentNullException>(() =>
            Bounded(Start<int, int>(fromPlan: true, null!, static item => Ok(item), 2))
        );

        // assert
        Assert.Equal("source", fluent.ParamName);
        Assert.Equal("source", planned.ParamName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_Finish_When_AHundredThousandItemsNeverSuspend(bool fromPlan)
    {
        // arrange
        var done = 0;

        // act
        var result = await Bounded(Start(fromPlan, Enumerable.Range(0, 100_000), static item => Ok(item), 4));
        var unit = await Bounded(
            TestExecutor
                .ExecuteAsync(
                    Flow.ParallelForEach(Enumerable.Range(0, 100_000), _ => Note(done++), 4),
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());

        // assert
        Assert.Equal(100_000, result.Value.Length);
        Assert.True(unit.IsOk);
        Assert.Equal(100_000, done);

        static IStep<Unit> Note(int _) => Ok();
    }

    [Fact]
    public async Task Run_Should_ReturnAnEmptyArray_When_ThePlanDoesNotCollectResults()
    {
        // arrange
        var item = PlanNode.Parameter<int>("item");
        var plan = new Plan<Root<int>, ImmutableArray<int>>(
            PlanNode.ParallelForEach(
                PlanNode.Ok<Root<int>, IEnumerable<int>>([1, 2, 3]),
                PlanNode.Lambda(item, PlanNode.Ok<Root<int>, int>(1)),
                collectResults: false));

        // act
        var result = await Bounded(
            StepRuntime
                .Default.RunAsync(
                    plan,
                    new Root<int>(),
                    StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken))
                .AsTask());

        // assert
        Assert.False(result.Value.IsDefault);
        Assert.Empty(result.Value);
    }

    [Fact]
    public async Task Run_Should_KeepNothingPerItem_When_AMillionUnitItemsSuspend()
    {
        // arrange
        const int count = 1_000_000;
        const int limit = 8;
        const int every = 100_000;
        var parked = Enumerable.Range(0, count / every).Select(_ => Gate()).ToArray();
        var arrived = new int[count / every];
        var alive = new long[count / every];
        var done = 0;
        Func<int, IStep<Unit>> body = index => new Leaf<Unit>(async _ =>
        {
            await Task.Yield();
            var sample = index / every;
            if (index % every < limit)
            {
                // Sample while these items hold every slot: nothing else runs or allocates then.
                if (Interlocked.Increment(ref arrived[sample]) == limit)
                {
                    alive[sample] = GC.GetTotalMemory(forceFullCollection: true);
                    parked[sample].SetResult();
                }

                await parked[sample].Task;
            }

            Interlocked.Increment(ref done);
            return Ok();
        });
        var step = Flow.ParallelForEach(Enumerable.Range(0, count), body, limit);
        var before = GC.GetTotalMemory(forceFullCollection: true);

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.True(result.IsOk);
        Assert.Equal(count, done);
        Assert.All(alive, bytes => Assert.InRange(bytes - before, long.MinValue, (1024 * 1024) - 1));
    }

    private static async Task AssertOverlap(bool fromPlan, int limit, int count, int expected)
    {
        // arrange
        var source = new Source(count);
        var items = new GatedItems(count);

        // act
        var run = Start(fromPlan, source, items.Step, limit);
        var started = items.Started.Length;
        var pulled = source.Pulled;
        items.ReleaseAll();
        var result = await Bounded(run);

        // assert
        Assert.Equal((expected, expected), (started, pulled));
        Assert.Equal(count, result.Value.Length);
    }

    private static Task<Result<ImmutableArray<TResult>>> Start<TItem, TResult>(
        bool fromPlan,
        IEnumerable<TItem> source,
        Func<TItem, IStep<TResult>> body,
        int limit)
        => Start(fromPlan, source, body, limit, TestContext.Current.CancellationToken);

    private static Task<Result<ImmutableArray<TResult>>> Start<TItem, TResult>(
        bool fromPlan,
        IEnumerable<TItem> source,
        Func<TItem, IStep<TResult>> body,
        int limit,
        CancellationToken cancellationToken)
    {
        if (!fromPlan)
        {
            return TestExecutor
                .ExecuteAsync(Flow.ParallelForEach(source, body, limit), cancellationToken: cancellationToken)
                .AsTask();
        }

        var plan = new Plan<Root<TResult>, ImmutableArray<TResult>>(
            Loop<Root<TResult>, TItem, TResult>(source, body, limit));
        return StepRuntime
            .Default.RunAsync(
                plan,
                new Root<TResult>(),
                StepRuntime.Default.CreateContext(cancellationToken: cancellationToken))
            .AsTask();
    }

    // Runs the loop as the cleanup of a step. A caller source is canceled by that step, before cleanup starts.
    private static Task<Result<int>> StartAsCleanup(
        bool fromPlan,
        IEnumerable<int> source,
        Func<int, IStep<int>> body,
        int limit,
        CancellationTokenSource? caller = null)
    {
        var guarded = new Leaf<int>(_ =>
        {
            caller?.Cancel();
            return new(Ok(1));
        });
        var token = caller?.Token ?? TestContext.Current.CancellationToken;
        if (!fromPlan)
        {
            var cleanup = Flow.ParallelForEach(source, body, limit).Map(static _ => default(Unit));
            return TestExecutor.ExecuteAsync(guarded.Finally(cleanup), cancellationToken: token).AsTask();
        }

        var results = PlanNode.Parameter<ImmutableArray<int>>("results");
        var plan = new Plan<Root<int, int>, int>(
            PlanNode.Finally(
                PlanNode.CallAsync<Root<int, int>, Leaf<int>, int>((ref _, _) => guarded),
                PlanNode.Map(
                    Loop<Root<int, int>, int, int>(source, body, limit),
                    PlanNode.Lambda(results, PlanNode.Ok<Root<int, int>, Unit>(default(Unit))))));
        return StepRuntime
            .Default.RunAsync(plan, new Root<int, int>(), StepRuntime.Default.CreateContext(cancellationToken: token))
            .AsTask();
    }

    private static ParallelForEachNode<TRoot, TItem, TResult> Loop<TRoot, TItem, TResult>(
        IEnumerable<TItem> source,
        Func<TItem, IStep<TResult>> body,
        int limit)
    {
        var item = PlanNode.Parameter<TItem>("item");
        return PlanNode.ParallelForEach(
            PlanNode.Ok<TRoot, IEnumerable<TItem>>((ref _, _) => source),
            PlanNode.Lambda(
                item,
                PlanNode.CallAsync<TRoot, IStep<TResult>, TResult>((ref _, scope) => body(scope.Get(item)), [item])),
            PlanNode.Ok<TRoot, int>(limit));
    }

    private static Leaf<Unit> Note(List<string> log, string entry)
        => new(_ =>
        {
            log.Add(entry);
            return new(Ok());
        });

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Task Bounded(Task task) => task.WaitAsync(s_limit, TestContext.Current.CancellationToken);

    private static Task<T> Bounded<T>(Task<T> task) => task.WaitAsync(s_limit, TestContext.Current.CancellationToken);

    private readonly record struct Root<T> : IStep<ImmutableArray<T>>
    {
        private static readonly Plan<Root<T>, ImmutableArray<T>> s_plan = new(
            PlanNode.LeafAsync<Root<T>, ImmutableArray<T>>(
                static (ref _, context) => Execute(context),
                CallContract.Empty,
                []));

        IPlan<ImmutableArray<T>> IStep<ImmutableArray<T>>.Plan => s_plan;

        private static ValueTask<Result<ImmutableArray<T>>> Execute(StepContext context)
            => throw new NotSupportedException();
    }

    private readonly record struct Root<T, TValue> : IStep<TValue>
    {
        private static readonly Plan<Root<T, TValue>, TValue> s_plan = new(
            PlanNode.LeafAsync<Root<T, TValue>, TValue>(
                static (ref _, context) => Execute(context),
                CallContract.Empty,
                []));

        IPlan<TValue> IStep<TValue>.Plan => s_plan;

        private static ValueTask<Result<TValue>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private record struct MutableRoot(int Value) : IStep<ImmutableArray<int>>
    {
        private static readonly Plan<MutableRoot, ImmutableArray<int>> s_plan = new(
            PlanNode.LeafAsync<MutableRoot, ImmutableArray<int>>(
                static (ref _, context) => Execute(context),
                CallContract.Empty,
                []));

        readonly IPlan<ImmutableArray<int>> IStep<ImmutableArray<int>>.Plan => s_plan;

        private static ValueTask<Result<ImmutableArray<int>>> Execute(StepContext context)
            => throw new NotSupportedException();
    }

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

    // Items that ignore cancellation and end when the test releases them. An item returns ten times its number
    // unless the test says otherwise.
    private sealed class GatedItems
    {
        private readonly TaskCompletionSource[] _entered;
        private readonly TaskCompletionSource[] _released;
        private readonly Func<Result<int>>?[] _ends;
        private readonly TaskCompletionSource _canceled = Gate();

        public GatedItems(int count)
        {
            _entered = [.. Enumerable.Range(0, count).Select(_ => Gate())];
            _released = [.. Enumerable.Range(0, count).Select(_ => Gate())];
            _ends = new Func<Result<int>>?[count];
        }

        public CancellationToken LoopToken { get; private set; }

        public int[] Started
            => [.. Enumerable.Range(0, _entered.Length).Where(item => _entered[item].Task.IsCompleted)];

        public void Ends(int item, Func<Result<int>> end) => _ends[item] = end;

        public IStep<int> Step(int item)
            => new Leaf<int>(async context =>
            {
                if (!_entered.Any(entered => entered.Task.IsCompleted))
                {
                    LoopToken = context.CancellationToken;
                    context.CancellationToken.UnsafeRegister(_ => _canceled.TrySetResult(), null);
                }

                _entered[item].SetResult();
                await _released[item].Task;
                return _ends[item] is { } end ? end() : Ok(item * 10);
            });

        public Task Entered(int item) => Bounded(_entered[item].Task);

        // Completes once the loop has recorded why it stops and canceled its token.
        public Task LoopCanceled() => Bounded(_canceled.Task);

        public void Release(int item) => _released[item].TrySetResult();

        public void ReleaseAll()
        {
            foreach (var released in _released)
            {
                released.TrySetResult();
            }
        }
    }

    // A source of the numbers from zero that watches how it is read.
    private sealed class Source(int count) : IEnumerable<int>, IEnumerator<int>
    {
        private int _inside;
        private int _current = -1;

        public Action? Enumerating { get; init; }

        public Action<int>? Moving { get; set; }

        public Action<int>? Reading { get; set; }

        public Action? Disposing { get; init; }

        public int Enumerators { get; private set; }

        public int Pulled { get; private set; }

        public int Disposals { get; private set; }

        public bool Reentered { get; private set; }

        public int Current
        {
            get
            {
                Enter();
                try
                {
                    Reading?.Invoke(_current);
                    return _current;
                }
                finally
                {
                    Leave();
                }
            }
        }

        object IEnumerator.Current => Current;

        public IEnumerator<int> GetEnumerator()
        {
            Enumerating?.Invoke();
            Enumerators++;
            return this;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public bool MoveNext()
        {
            Enter();
            try
            {
                Moving?.Invoke(_current + 1);
                if (_current + 1 >= count)
                {
                    return false;
                }

                _current++;
                Pulled++;
                return true;
            }
            finally
            {
                Leave();
            }
        }

        public void Reset() => throw new NotSupportedException();

        public void Dispose()
        {
            Disposals++;
            Disposing?.Invoke();
        }

        private void Enter()
        {
            if (Interlocked.Exchange(ref _inside, 1) == 1)
            {
                Reentered = true;
            }
        }

        private void Leave() => Volatile.Write(ref _inside, 0);
    }
}
