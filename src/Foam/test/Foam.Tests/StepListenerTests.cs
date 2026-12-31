using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Foam.Resilience;
using Foam.Testing;
using Foam.Tests.GroupedStepNames;
using static Foam.Flow;
using static Foam.Resilience.Schedule;
namespace Foam.Tests.StepListeners;

public sealed class StepListenerTests
{
    [Fact]
    public async Task ExecuteAsync_Should_ReportGroupNames_When_ThePlanCallsGroupedSteps()
    {
        // arrange
        var listener = new Recording(step => step.Type != typeof(DeleteBoth));

        // act
        await RunAsync(listener, new DeleteBoth());

        // assert
        Assert.Equal(["Clients.Write.Delete", "Apis.Write.Delete"], listener.Selected.Select(step => step.Name));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheLeaf_When_ACompositionCallsIt()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();

        // act
        var result = await RunAsync(listener, new ObservedCheckout(1));

        // assert
        Assert.Equal(10, result.Value);
        Assert.Equal(["start ChargeObserved", "end ChargeObserved"], listener.Events);
        var step = Assert.Single(listener.Selected);
        Assert.Equal(typeof(ChargeObserved), step.Type);
        Assert.Equal("ChargeObserved", step.Name);
        Assert.NotNull(step.Location);
        Assert.True(step.IsSynchronous);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheStep_When_TheApplicationRunsIt()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();

        // act
        var result = await RunAsync(listener, new ChargeObserved(2));

        // assert
        Assert.Equal(20, result.Value);
        Assert.Equal(["start ChargeObserved", "end ChargeObserved"], listener.Events);
        Assert.Null(Assert.Single(listener.Selected).Location);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheSynchronousStep_When_TheRuntimeRunsIt()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();
        var runtime = new StepRuntime(listener);

        // act
        var result = await runtime.ExecuteAsync(new ChargeObserved(2), default);

        // assert
        Assert.Equal(20, result.Value);
        Assert.Equal(["start ChargeObserved", "end ChargeObserved"], listener.Events);
    }

    [Fact]
    public async Task Run_Should_ObserveTheSelectedCall_When_APlanRunsSynchronously()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();
        var runtime = new StepRuntime(listener);

        // act
        var result = await runtime.RunAsync(ObservedCheckout.Plan, new ObservedCheckout(1), default);

        // assert
        Assert.Equal(10, result.Value);
        Assert.Equal(["start ChargeObserved", "end ChargeObserved"], listener.Events);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReportEachAttempt_When_TheSelectedLeafIsRetried()
    {
        // arrange
        var listener = Recording.Of<FlakyObserved>();

        // act
        var result = await RunAsync(listener, new RetriedObserved(new StrongBox<int>()));

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal(
            [
                "start FlakyObserved",
                "failed FlakyObserved ObservedDecline in FlakyObserved",
                "end FlakyObserved",
                "start FlakyObserved",
                "end FlakyObserved"
            ],
            listener.Events);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheRetryOnce_When_ItIsSelected()
    {
        // arrange
        var listener = new Recording(step => step.Name == "Retry");

        // act
        var result = await RunAsync(listener, new RetriedObserved(new StrongBox<int>()));

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal(["start Retry", "end Retry"], listener.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_GiveNoLocation_When_NoCompositionWritesTheCall(bool chain)
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();
        var step = chain
            ? new ReadObserved(3).Then(value => new ChargeObserved(value))
            : (IStep<int>)new NextObserved(new ChargeObserved(3));

        // act
        await RunAsync(listener, step);

        // assert
        Assert.Null(Assert.Single(listener.Selected).Location);
    }

    [Fact]
    public async Task ExecuteAsync_Should_GiveTheLocation_When_ACompositionWritesAStepInput()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();

        // act
        await RunAsync(listener, new PassesCharge());

        // assert
        Assert.NotNull(Assert.Single(listener.Selected).Location);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheLeaf_When_ItRunsUnderATimeout()
    {
        // arrange
        var listener = new Recording(step => step.Type == typeof(ChargeObserved) || step.Name == "Timeout");

        // act
        var result = await RunAsync(listener, new TimedObserved(3));

        // assert
        Assert.Equal(30, result.Value);
        Assert.Equal(["start Timeout", "start ChargeObserved", "end ChargeObserved", "end Timeout"], listener.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_ObserveTheStep_When_ItIsAStepInput(bool insideAComposition)
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();
        var step = insideAComposition ? new PassesCharge() : (IStep<int>)new NextObserved(new ChargeObserved(3));

        // act
        var result = await RunAsync(listener, step);

        // assert
        Assert.Equal(31, result.Value);
        Assert.Equal(["start ChargeObserved", "end ChargeObserved"], listener.Events);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheStep_When_AFluentChainRunsIt()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();

        // act
        var result = await RunAsync(listener, new ReadObserved(2).Then(value => new ChargeObserved(value)));

        // assert
        Assert.Equal(20, result.Value);
        Assert.Equal(["start ChargeObserved", "end ChargeObserved"], listener.Events);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveEveryLevel_When_TheCompositionIsRecursive()
    {
        // arrange
        var listener = Recording.Of<ReadObserved>();

        // act
        var result = await RunAsync(listener, new CountDownObserved(3));

        // assert
        Assert.Equal(100, result.Value);
        Assert.Equal(5, listener.Events.Count(entry => entry == "start ReadObserved"));
        Assert.Equal(2, listener.Asked.Count(step => step.Type == typeof(ReadObserved)));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveBothBranches_When_TheyRunInWhenAll()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();

        // act
        var result = await RunAsync(listener, new BothObserved());

        // assert
        Assert.Equal((10, 20), result.Value);
        Assert.Equal(2, listener.Events.Count(entry => entry == "start ChargeObserved"));
        Assert.Equal(2, listener.Events.Count(entry => entry == "end ChargeObserved"));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheLeaf_When_AGenericWrapperRunsIt()
    {
        // arrange
        var listener = new Recording(step =>
            step.Name == "Audits.AuditObserved" || step.Type == typeof(ChargeObserved)
        );

        // act
        var result = await RunAsync(listener, new WrappedObserved());

        // assert
        Assert.Equal(10, result.Value);
        Assert.Equal(
            ["start Audits.AuditObserved", "start ChargeObserved", "end ChargeObserved", "end Audits.AuditObserved"],
            listener.Events);
        Assert.Equal(typeof(Audits.AuditObserved<int>), listener.Selected.First().Type);
    }

    [Theory]
    [InlineData("application")]
    [InlineData("composition")]
    [InlineData("input")]
    [InlineData("passed-input")]
    public async Task ExecuteAsync_Should_ObserveTheHandwrittenStep_When_ItRuns(string caller)
    {
        // arrange
        var listener = Recording.Of<HandwrittenCharge>();
        var step = caller switch
        {
            "application" => new HandwrittenCharge(3),
            "composition" => new BuildsHandwritten(3),
            "passed-input" => new PassesHandwritten(),
            _ => (IStep<int>)new NextObserved(new HandwrittenCharge(2))
        };

        // act
        var result = await RunAsync(listener, step);

        // assert
        Assert.Equal(3, result.Value);
        Assert.Equal(["start HandwrittenCharge", "end HandwrittenCharge"], listener.Events);
        var selected = Assert.Single(listener.Selected);
        Assert.False(selected.IsSynchronous);
        Assert.Equal(caller is "composition" or "passed-input", selected.Location is not null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_AskOnceForBothCalls_When_OnlyTheRunShowsTheStepType(bool synchronous)
    {
        // arrange
        var listener = new Recording(step =>
            step.Type == typeof(HandwrittenCharge) || step.Type == typeof(HandwrittenSyncCharge)
        );
        var runtime = new StepRuntime(listener);
        IStep<int> step = synchronous ? new BuildsSyncTwice() : new BuildsTwice();

        // act
        await RunAsync(runtime, step);
        var result = await RunAsync(runtime, step);

        // assert
        Assert.Equal(1, result.Value);
        var type = synchronous ? typeof(HandwrittenSyncCharge) : typeof(HandwrittenCharge);
        var asked = Assert.Single(listener.Asked, info => info.Type == type);
        Assert.Null(asked.Location);
        Assert.Equal(Enumerable.Repeat(asked, 4), listener.Selected);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheHandwrittenStep_When_ItIsSynchronous()
    {
        // arrange
        var listener = Recording.Of<HandwrittenSyncCharge>();
        var runtime = new StepRuntime(listener);

        // act
        var result = await runtime.ExecuteAsync(new HandwrittenSyncCharge(3), default);

        // assert
        Assert.Equal(3, result.Value);
        Assert.Equal(["start HandwrittenSyncCharge", "end HandwrittenSyncCharge"], listener.Events);
        Assert.True(Assert.Single(listener.Selected).IsSynchronous);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_ObserveTheStep_When_ItsPlanIsNotFoams(bool insideAComposition)
    {
        // arrange
        var listener = Recording.Of<OwnPlanCharge>();
        IStep<int> step = insideAComposition ? new RunsThenReads(new OwnPlanCharge(3)) : new OwnPlanCharge(3);

        // act
        var result = await RunAsync(listener, step);

        // assert
        Assert.Equal(insideAComposition ? 0 : 3, result.Value);
        Assert.Equal(["start OwnPlanCharge", "end OwnPlanCharge"], listener.Events);
    }

    [Theory]
    [InlineData(-1, "failed ChargeObserved ObservedDecline in ChargeObserved")]
    [InlineData(99, "threw ChargeObserved InvalidOperationException in ChargeObserved")]
    public async Task ExecuteAsync_Should_ReportTheOutcomeInsideTheScope_When_ACallDoesNotSucceed(
        int amount,
        string expected)
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();

        // act
        var error = await Record.ExceptionAsync(async () => await RunAsync(listener, new ObservedCheckout(amount)));

        // assert
        Assert.Equal(amount == 99, error is InvalidOperationException);
        Assert.Equal(["start ChargeObserved", expected, "end ChargeObserved"], listener.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_ReportTheCancellationInsideTheScope_When_TheStepIsCanceled(
        bool fromApplication)
    {
        // arrange
        var listener = Recording.Of<BlockObserved>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var caller = new CancellationTokenSource();
        var step = fromApplication ? new BlockObserved(entered) : (IStep<int>)new CallsBlockObserved(entered);
        var pending = RunAsync(new StepRuntime(listener), step, caller.Token).AsTask();
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);

        // act
        caller.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.True(pending.IsCanceled);
        Assert.Equal(caller.Token, error.CancellationToken);
        Assert.Equal(
            ["start BlockObserved", "canceled BlockObserved in BlockObserved", "end BlockObserved"],
            listener.Events);
    }

    [Fact]
    public async Task ExecuteAsync_Should_DisposeTheScopeAfterTheStep_When_TheStepSuspends()
    {
        // arrange
        var listener = Recording.Of<WaitObserved>();
        var value = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        // act
        var pending = RunAsync(listener, new CallsWaitObserved(value.Task)).AsTask();
        var whileSuspended = listener.Events;
        value.SetResult(4);
        var result = await pending;

        // assert
        Assert.Equal(4, result.Value);
        Assert.Equal(["start WaitObserved"], whileSuspended);
        Assert.Equal(["start WaitObserved", "end WaitObserved"], listener.Events);
        Assert.Null(Activity.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_NestTheListenersInOrder_When_TwoSelectOneStep(bool fromApplication)
    {
        // arrange
        var events = new ConcurrentQueue<string>();
        var first = new Recording(step => step.Type == typeof(ChargeObserved), events, "first ");
        var second = new Recording(step => step.Type == typeof(ChargeObserved), events, "second ");
        var executor = new StepExecutor(new StepRuntime(first, second));
        IStep<int> step = fromApplication ? new ChargeObserved(-1) : new ObservedCheckout(-1);

        // act
        var result = await executor.ExecuteAsync(step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(typeof(ObservedDecline), result.Error.Type);
        Assert.Equal(
            [
                "first start ChargeObserved",
                "second start ChargeObserved",
                "second failed ChargeObserved ObservedDecline in second ChargeObserved",
                "second end ChargeObserved",
                "first failed ChargeObserved ObservedDecline in first ChargeObserved",
                "first end ChargeObserved"
            ],
            events);
    }

    [Theory]
    [InlineData("Execute", 1)]
    [InlineData("StepFailure", -1)]
    [InlineData("StepException", 99)]
    [InlineData("Dispose", 1)]
    public async Task ExecuteAsync_Should_EndTheStepWithTheException_When_AListenerThrows(string member, int amount)
    {
        // arrange
        var events = new ConcurrentQueue<string>();
        var outer = new Recording(step => step.Type == typeof(ChargeObserved), events, "");
        var inner = new ThrowingListener(member);
        var executor = new StepExecutor(new StepRuntime(outer, inner));

        // act
        var error = await Assert.ThrowsAsync<ListenerException>(async () =>
            await executor.ExecuteAsync(new ObservedCheckout(amount), TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal(member, error.Message);
        Assert.Equal(
            ["start ChargeObserved", "threw ChargeObserved ListenerException in ChargeObserved", "end ChargeObserved"],
            events);
        Assert.Equal(member == "Execute" ? 0 : 1, inner.Disposed);
        Assert.Null(Activity.Current);
    }

    [Fact]
    public async Task ExecuteAsync_Should_EndTheStepWithTheException_When_StepCanceledThrows()
    {
        // arrange
        var listener = new ThrowingListener("StepCanceled", typeof(CancelObserved));
        using var caller = new CancellationTokenSource();
        var executor = new StepExecutor(new StepRuntime(listener));

        // act
        var error = await Assert.ThrowsAsync<ListenerException>(async () =>
            await executor.ExecuteAsync(new CancelObserved(caller, true), caller.Token)
        );

        // assert
        Assert.Equal("StepCanceled", error.Message);
        Assert.Equal(1, listener.Disposed);
    }

    [Fact]
    public async Task ExecuteAsync_Should_AskAgain_When_CanHandleThrew()
    {
        // arrange
        var throws = true;
        var listener = new Recording(step =>
        {
            if (step.Type != typeof(ChargeObserved))
            {
                return false;
            }

            if (throws)
            {
                throws = false;
                throw new ListenerException("CanHandle");
            }

            return true;
        });
        var runtime = new StepRuntime(listener);

        // act
        var error = await Assert.ThrowsAsync<ListenerException>(async () =>
            await RunAsync(runtime, new ObservedCheckout(1))
        );
        var result = await RunAsync(runtime, new ObservedCheckout(1));

        // assert
        Assert.Equal("CanHandle", error.Message);
        Assert.Equal(10, result.Value);
        Assert.Equal(["start ChargeObserved", "end ChargeObserved"], listener.Events);
        Assert.Equal(2, listener.Asked.Count(step => step.Type == typeof(ChargeObserved)));
    }

    [Theory]
    [InlineData("step")]
    [InlineData("plan")]
    public async Task ExecuteAsync_Should_ReportAThrowingCanHandleThroughTheTask_When_ThePlanIsPrepared(string entry)
    {
        // arrange
        var runtime = new StepRuntime(new Recording(_ => throw new ListenerException("CanHandle")));
        var token = TestContext.Current.CancellationToken;

        // act
        var pending =
            entry == "step"
                ? runtime.ExecuteAsync(new ObservedCheckout(1), default)
                : runtime.RunAsync(ObservedCheckout.Plan, new ObservedCheckout(1), default);

        // assert
        Assert.True(pending.IsFaulted);
        await Assert.ThrowsAsync<ListenerException>(() => pending.AsTask().WaitAsync(token));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheCall_When_ItIsTheWholeComposition()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();

        // act
        var result = await RunAsync(listener, new OnlyCharges(1));

        // assert
        Assert.Equal(10, result.Value);
        Assert.Equal([typeof(ChargeObserved)], listener.Selected.Select(step => step.Type));
        Assert.Equal(["start ChargeObserved", "end ChargeObserved"], listener.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_HideTheObservationFromTheStackTrace_When_TheStepThrows(bool suspends)
    {
        // arrange
        var listener = new Recording(step => step.Type == typeof(ChargeObserved) || step.Type == typeof(ThrowObserved));
        IStep<int> step = suspends ? new CallsThrowObserved() : new ObservedCheckout(99);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await RunAsync(listener, step));

        // assert
        Assert.DoesNotContain("Observe(", error.StackTrace);
        Assert.DoesNotContain(nameof(StepRuntime) + ".", error.StackTrace);
        Assert.DoesNotContain("ObserveAsync", error.StackTrace);
        Assert.Contains("Execute()", error.StackTrace);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task ExecuteAsync_Should_EndAsTheUnobservedRun_When_WrappersHoldNoSelectedCall(int amount)
    {
        // arrange: a compiled composition calls the wrappers, which are prepared without knowing their child.
        var listener = new Recording(_ => false);
        var runtime = new StepRuntime(listener);

        // act
        var expected = await RunAsync(StepRuntime.Default, new WrappedCharge(amount));
        var actual = await RunAsync(runtime, new WrappedCharge(amount));

        // assert
        Assert.Equal(expected.IsOk, actual.IsOk);
        Assert.Equal(
            expected.IsOk ? expected.Value : expected.Error.Value,
            actual.IsOk ? actual.Value : actual.Error.Value);
        Assert.Empty(listener.Events);
    }

    [Theory]
    [InlineData("for-each", "ChargeObserved ChargeObserved")]
    [InlineData("finally", "Audits.NotifyObserved")]
    [InlineData("using", "ChargeObserved Audits.NotifyObserved")]
    [InlineData("provide", "ChargeObserved")]
    [InlineData("or-else", "ChargeObserved")]
    [InlineData("choice", "ChargeObserved")]
    public async Task ExecuteAsync_Should_ObserveTheSelectedCall_When_AnOperatorRunsIt(string operation, string calls)
    {
        // arrange
        var listener = new Recording(step =>
            step.Type == typeof(ChargeObserved) || step.Type == typeof(Audits.NotifyObserved)
        );
        IStep<int> step = operation switch
        {
            "for-each" => new EachCharged().Map(values => values.Sum()),
            "finally" => new NotifiedAfter(),
            "using" => new UsedCharge(),
            "provide" => new ProvidedCharge(),
            "or-else" => new RecoveredCharge(),
            _ => new ChosenCharge(true)
        };

        // act
        var expected = await RunAsync(StepRuntime.Default, step);
        var actual = await RunAsync(listener, step);

        // assert
        Assert.Equal(expected.Value, actual.Value);
        Assert.Equal(
            calls.Split(' '),
            listener.Events.Where(entry => entry.StartsWith("start", StringComparison.Ordinal)).Select(e => e[6..]));
    }

    [Fact]
    public async Task ExecuteAsync_Should_AskOncePerCallSite_When_ManyFirstRunsOverlap()
    {
        // arrange
        var active = 0;
        var overlapped = false;
        var listener = new Recording(step =>
        {
            overlapped |= Interlocked.Increment(ref active) != 1;
            Thread.Yield();
            Interlocked.Decrement(ref active);
            return step.Type == typeof(ChargeObserved);
        });
        var runtime = new StepRuntime(listener);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = Enumerable
            .Range(0, 64)
            .Select(_ =>
                Task.Run(
                    async () =>
                    {
                        await start.Task;
                        return (await RunAsync(runtime, new ObservedCheckout(1))).Value;
                    },
                    TestContext.Current.CancellationToken)
            )
            .ToArray();

        // act
        start.SetResult();
        var values = await Task.WhenAll(runs);

        // assert
        Assert.All(values, value => Assert.Equal(10, value));
        Assert.False(overlapped);
        Assert.Equal(
            [typeof(ChargeObserved), typeof(ObservedCheckout), typeof(ReadObserved)],
            listener.Asked.Select(step => step.Type).OrderBy(type => type.Name));
        Assert.Equal(64, listener.Events.Count(entry => entry == "start ChargeObserved"));
    }

    [Fact]
    public async Task ExecuteAsync_Should_KeepTheCompiledMethod_When_NoCallIsSelected()
    {
        // arrange
        var listener = new Recording(_ => false);
        var selecting = Recording.Of<ChargeObserved>();

        // act
        var unselected = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await RunAsync(listener, new ObservedCheckout(99))
        );
        var selected = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await RunAsync(selecting, new ObservedCheckout(99))
        );

        // assert: only the compiled method of the composition is a frame of it.
        Assert.Contains(nameof(ObservedCheckout), unselected.StackTrace);
        Assert.Contains(nameof(ObservedCheckout), selected.StackTrace);
    }

    [Fact]
    public async Task ExecuteAsync_Should_KeepTheCompiledMethod_When_AnAsyncCallIsNotSelected()
    {
        // arrange
        var listener = new Recording(_ => false);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await RunAsync(listener, new CallsThrowObserved())
        );

        // assert: only the compiled method of the composition is a frame of it.
        Assert.Contains(nameof(CallsThrowObserved), error.StackTrace);
    }

    [Fact]
    public void ExecuteAsync_Should_NotAllocateMore_When_NoCallIsSelected()
    {
        // arrange
        var plain = new StepRuntime();
        var listening = new StepRuntime(new Recording(_ => false));
        IStep<int> step = new ObservedCheckout(1);

        // act
        var expected = Measure(plain);
        var actual = Measure(listening);

        // assert
        Assert.Equal(expected, actual);

        long Measure(StepRuntime runtime)
            => Allocations.MeasureSmallestRound(
                () =>
                {
                    var pending = runtime.ExecuteAsync(step, default);
                    return pending.IsCompletedSuccessfully && pending.Result.Value == 10;
                },
                iterations: 1024);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_NotCallTheListener_When_CancellationRefusesTheStep(bool fromApplication)
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();
        using var caller = new CancellationTokenSource();
        IStep<int> step = fromApplication ? new ChargeObserved(1) : new CancelsThenCharges(caller);
        if (fromApplication)
        {
            caller.Cancel();
        }

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await RunAsync(new StepRuntime(listener), step, caller.Token)
        );

        // assert
        Assert.Equal(caller.Token, error.CancellationToken);
        Assert.Empty(listener.Events);
    }

    [Fact]
    public void InvokeAsync_Should_ThrowRightAway_When_TheTokenIsCanceledBeforeTheCall()
    {
        // arrange
        var listener = Recording.Of<HandwrittenCharge>();
        var context = new StepRuntime(listener).CreateContext(cancellationToken: new(canceled: true));

        // act: the exception must not come through the task.
        Assert.Throws<OperationCanceledException>(() => { _ = context.InvokeAsync(new HandwrittenCharge(3)); });

        // assert
        Assert.Empty(listener.Asked);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReportAnException_When_TheStepIsCanceledAndItsTokenIsNot()
    {
        // arrange
        var listener = Recording.Of<CancellationProbe<int>>();
        var step = new CancellationProbe<int>(static _ => throw new OperationCanceledException());

        // act
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await RunAsync(listener, step));

        // assert
        Assert.Equal(
            [
                "start CancellationProbe",
                "threw CancellationProbe OperationCanceledException in CancellationProbe",
                "end CancellationProbe"
            ],
            listener.Events);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExecuteAsync_Should_RunTheAdmittedChild_When_ItsFactoryCancelsTheToken(
        bool knownType,
        bool twoListeners)
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var events = new ConcurrentQueue<string>();
        var listeners =
            Enumerable
                .Range(0, twoListeners ? 2 : 1)
                .Select(_ => new Recording(step => step.Type == typeof(CancellationProbe<int>), events, ""))
                .ToArray<StepListener>();
        var step = knownType
            ? new FactoryCancels(caller)
            : Ok()
                .Then(_ =>
                {
                    caller.Cancel();
                    return (IStep<int>)new CancellationProbe<int>(_ => Ok(17));
                });

        // act
        var result = await new StepExecutor(new StepRuntime(listeners)).ExecuteAsync(step, caller.Token);

        // assert
        Assert.Equal(17, result.Value);
        Assert.Equal(listeners.Length, events.Count(entry => entry == "start CancellationProbe"));
        Assert.DoesNotContain(events, entry => entry.StartsWith("canceled", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_RunTheAdmittedStep_When_AListenerCancelsTheToken(bool invoked)
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var recording = Recording.Of<HandwrittenCharge>();
        var runtime = new StepRuntime(recording, new CancelingListener(caller));
        var context = runtime.CreateContext(cancellationToken: caller.Token);
        var step = new HandwrittenCharge(3);

        // act
        var result = invoked ? await context.InvokeAsync(step) : await runtime.ExecuteAsync(step, context);

        // assert
        Assert.True(caller.IsCancellationRequested);
        Assert.Equal(3, result.Value);
        Assert.Equal(["start HandwrittenCharge", "end HandwrittenCharge"], recording.Events);
    }

    [Theory]
    [InlineData("leaf", typeof(ChargeObserved))]
    [InlineData("async-leaf", typeof(WaitObserved))]
    [InlineData("composition", typeof(ObservedCheckout))]
    [InlineData("nested", typeof(ChargeObserved))]
    public async Task ExecuteAsync_Should_EndAsTheUnobservedRun_When_AFactoryCancelsBeforeASelectedCall(
        string child,
        Type selected)
    {
        // arrange
        async Task<string> OutcomeAsync(StepRuntime runtime)
        {
            using var caller = new CancellationTokenSource();
            IStep<int> step = child switch
            {
                "leaf" => new CancelsForCharge(caller),
                "async-leaf" => new CancelsForWait(caller),
                "composition" => new CancelsForCheckout(caller),
                _ => new CancelsForNestedCharge(caller)
            };

            try
            {
                var result = await RunAsync(runtime, step, caller.Token);
                return "value " + result.Value;
            }
            catch (OperationCanceledException error) when (error.CancellationToken == caller.Token)
            {
                return "canceled";
            }
        }

        // act
        var expected = await OutcomeAsync(StepRuntime.Default);
        var actual = await OutcomeAsync(new StepRuntime(new Recording(step => step.Type == selected)));

        // assert
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_CollectThePlanBuiltAtRunTime_When_ItsStaticCalleeLives(bool calleeFirst)
    {
        // arrange
        var runtime = new StepRuntime(Recording.Of<ChargeObserved>());
        if (calleeFirst)
        {
            await RunAsync(runtime, new ObservedCheckout(1));
        }

        // act
        var plan = await RunBuiltPlanAsync(runtime);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var result = await RunAsync(runtime, new ObservedCheckout(2));

        // assert
        Assert.False(plan.IsAlive);
        Assert.Equal(20, result.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveEveryItem_When_TheSelectedCallIsInAParallelLoop()
    {
        // arrange
        var listener = Recording.Of<HoldObserved>();
        var item = PlanNode.Parameter<int>("item");
        var plan = new Plan<LoopRoot, ImmutableArray<int>>(
            PlanNode.ParallelForEach(
                PlanNode.Ok<LoopRoot, IEnumerable<int>>(static (ref _, _) => [1, 2, 3]),
                PlanNode.Lambda(
                    item,
                    PlanNode.CallAsync<LoopRoot, HoldObserved, int>(
                        (ref root, scope) => new(scope.Get(item), root.Rendezvous),
                        [item])),
                PlanNode.Ok<LoopRoot, int>(3)));
        var context = default(StepContext);

        // act
        var expected = await StepRuntime.Default.ExecuteAsync(plan, new LoopRoot(new Rendezvous(3)), context);
        var actual = await new StepRuntime(listener).ExecuteAsync(plan, new LoopRoot(new Rendezvous(3)), context);

        // assert
        Assert.Equal([10, 20, 30], actual.Value);
        Assert.Equal(expected.Value, actual.Value);
        Assert.Equal(Enumerable.Repeat("start HoldObserved", 3), listener.Events.Take(3));
        Assert.Equal(3, listener.Events.Count(entry => entry == "end HoldObserved"));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheBranches_When_TheSelectedCallIsInAValidateBranch()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();
        var plan = new Plan<BuiltRoot, (int, int)>(
            PlanNode.Validate<BuiltRoot, (int, int)>([
                PlanNode.ValidateBranch<BuiltRoot, (int, int), int>(
                    PlanNode.CallAsync<BuiltRoot, ChargeObserved, int>(static (ref _, _) => new(-1)),
                    static (ref values, value) => values.Item1 = value),
                PlanNode.ValidateBranch<BuiltRoot, (int, int), int>(
                    PlanNode.CallAsync<BuiltRoot, ChargeObserved, int>(static (ref _, _) => new(2)),
                    static (ref values, value) => values.Item2 = value)
            ]));

        // act
        var expected = await StepRuntime.Default.ExecuteAsync(plan, new BuiltRoot(), default);
        var actual = await new StepRuntime(listener).ExecuteAsync(plan, new BuiltRoot(), default);

        // assert
        Assert.Equal(typeof(ValidationFailed), actual.Error.Type);
        Assert.Equal(expected.Error.Type, actual.Error.Type);
        Assert.Equal(
            [
                "start ChargeObserved",
                "failed ChargeObserved ObservedDecline in ChargeObserved",
                "end ChargeObserved",
                "start ChargeObserved",
                "end ChargeObserved"
            ],
            listener.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_ObserveEveryBranch_When_AGeneratedPlanValidatesTheSelectedCall(bool walked)
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();
        var plan = ValidatedCharges.Plan;
        Assert.True(plan.Root.HasCompiledMethod);
        if (walked)
        {
            plan = plan.WithoutCompiledMethods();
        }

        // act
        var result = await new StepRuntime(listener).ExecuteAsync(plan, new ValidatedCharges(), default);

        // assert: a direct call, a call in a linked plan and a call in a nested group, in that order.
        Assert.Equal(new ValidationFailed([new ObservedDecline(-1), new ObservedDecline(-3)]), result.Error.Value);
        Assert.Equal(
            [
                "start ChargeObserved",
                "failed ChargeObserved ObservedDecline in ChargeObserved",
                "end ChargeObserved",
                "start ChargeObserved",
                "end ChargeObserved",
                "start ChargeObserved",
                "failed ChargeObserved ObservedDecline in ChargeObserved",
                "end ChargeObserved"
            ],
            listener.Events);
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotOfferFoamSteps_When_EveryStepIsSelected()
    {
        // arrange
        var listener = new Recording(_ => true);
        var step = new ReadObserved(1)
            .Then(value => new ChargeObserved(value))
            .Map(value => value + 1)
            .Do(Flow.WhenAll(Ok(1), Ok(2)))
            .Finally(Ok());

        // act
        var result = await RunAsync(listener, step);

        // assert
        Assert.Equal(11, result.Value);
        Assert.Equal(["ChargeObserved", "ReadObserved"], listener.Selected.Select(info => info.Name).Order());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Constructor_Should_RejectTheListeners_When_OneIsNull(int index)
    {
        // arrange
        var listeners = new StepListener[2];
        listeners[1 - index] = new Recording(_ => true);

        // act
        var error = Assert.Throws<ArgumentNullException>(() => new StepRuntime(listeners));

        // assert
        Assert.Equal("listeners", error.ParamName);
    }

    [Fact]
    public async Task ExecuteAsync_Should_UseTheSameInstance_When_ACallRunsAgain()
    {
        // arrange
        var listener = Recording.Of<ChargeObserved>();
        var runtime = new StepRuntime(listener);

        // act
        await RunAsync(runtime, new ObservedCheckout(1));
        await RunAsync(runtime, new ObservedCheckout(2));

        // assert
        Assert.Equal(2, listener.Selected.Count);
        Assert.Same(listener.Selected.First(), listener.Selected.Last());
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheReplacement_When_ARewrittenPlanRuns()
    {
        // arrange
        var listener = Recording.Of<HandwrittenCharge>();
        var plan =
            ObservedCheckout.Plan.ReplaceAsync<ChargeObserved, HandwrittenCharge, int>(
                static step => new HandwrittenCharge(step.Amount + 1)
            );

        // act
        var result = await new StepRuntime(listener).ExecuteAsync(plan, new ObservedCheckout(1), default);

        // assert
        Assert.Equal(2, result.Value);
        Assert.Equal(["start HandwrittenCharge", "end HandwrittenCharge"], listener.Events);
    }

    [Theory]
    [InlineData("application")]
    [InlineData("new")]
    [InlineData("input")]
    [InlineData("sync-application")]
    [InlineData("sync-new")]
    [InlineData("sync-input")]
    public async Task ExecuteAsync_Should_KeepTheAmbientWrite_When_AnObservedHandwrittenStepCompletesAtOnce(
        string caller)
    {
        // arrange
        var listener = new Recording(step => step.Name.StartsWith("Handwritten", StringComparison.Ordinal));
        IStep<int> step = caller switch
        {
            "application" => new HandwrittenWrite(),
            "new" => new NewWriteThenReads(),
            "input" => new RunsThenReads(new HandwrittenWrite()),
            "sync-application" => new HandwrittenSyncWrite(),
            "sync-new" => new NewSyncWriteThenReads(),
            _ => new RunsThenReads(new HandwrittenSyncWrite())
        };

        // act: the application reads what a step it runs itself has written.
        async Task<(int Value, int Ambient, Activity? Current)> OutcomeAsync(StepRuntime runtime)
        {
            var result = await runtime.ExecuteAsync(step, default);
            return (result.Value, Ambient.Value, Activity.Current);
        }

        var expected = await OutcomeAsync(StepRuntime.Default);
        var actual = await OutcomeAsync(new StepRuntime(listener));

        // assert
        Assert.Equal(expected, actual);
        Assert.Equal(5, caller.EndsWith("application", StringComparison.Ordinal) ? actual.Ambient : actual.Value);
        Assert.Equal(2, listener.Events.Length);
    }

    [Fact]
    public async Task ExecuteAsync_Should_LoseTheAmbientWrite_When_AnObservedHandwrittenStepReturnsPending()
    {
        // arrange
        var listener = Recording.Of<HandwrittenPendingWrite>();
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        IStep<int> step = new HandwrittenPendingWrite(gate.Task);
        using var caller = new Activity("caller").Start();

        // act
        var unobserved = StepRuntime.Default.ExecuteAsync(step, default);
        var unobservedWrite = Ambient.Value;
        Ambient.Value = 0;
        var observed = new StepRuntime(listener).ExecuteAsync(step, default);
        var observedWrite = Ambient.Value;
        var callerActivity = Activity.Current;
        gate.SetResult(1);

        // assert: a known cost, see the remarks of StepListener.
        Assert.Equal(1, (await unobserved).Value);
        Assert.Equal(1, (await observed).Value);
        Assert.Equal(5, unobservedWrite);
        Assert.Equal(0, observedWrite);
        Assert.Same(caller, callerActivity);
        Assert.Equal(["start HandwrittenPendingWrite", "end HandwrittenPendingWrite"], listener.Events);
    }

    [Fact]
    public async Task ExecuteAsync_Should_KeepTheCallersActivity_When_TheFlowIsSuppressedAndTheStepSuspends()
    {
        // arrange
        var listener = Recording.Of<WaitObserved>();
        var runtime = new StepRuntime(listener);
        var value = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var caller = new Activity("caller").Start();
        ValueTask<Result<int>> pending;
        Activity? current;

        // act
        using (ExecutionContext.SuppressFlow())
        {
            pending = runtime.ExecuteAsync(new WaitObserved(value.Task), default);
            current = Activity.Current;
        }

        value.SetResult(4);
        var result = await pending;

        // assert
        Assert.Same(caller, current);
        Assert.Equal(4, result.Value);
        Assert.Equal(["start WaitObserved", "end WaitObserved"], listener.Events);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> RunBuiltPlanAsync(StepRuntime runtime)
    {
        var plan = new Plan<BuiltRoot, int>(
            PlanNode.Call<BuiltRoot, ObservedCheckout, int>(
                static (ref _, _) => new(1),
                static () => ObservedCheckout.__FoamSharedPlan));
        var result = await runtime.ExecuteAsync(plan, new BuiltRoot(), default);
        Assert.Equal(10, result.Value);
        return new(plan.Root);
    }

    internal static readonly AsyncLocal<int> Ambient = new();

    private static ValueTask<Result<T>> RunAsync<T>(StepListener listener, IStep<T> step)
        => RunAsync(new StepRuntime(listener), step);

    private static ValueTask<Result<T>> RunAsync<T>(StepRuntime runtime, IStep<T> step)
        => RunAsync(runtime, step, TestContext.Current.CancellationToken);

    private static ValueTask<Result<T>> RunAsync<T>(StepRuntime runtime, IStep<T> step, CancellationToken token)
        => new StepExecutor(runtime).ExecuteAsync(step, token);
}

// Records the calls of the runtime. Each execution has an activity, to show which scope an outcome is inside.
internal sealed class Recording(Func<StepInfo, bool> select, ConcurrentQueue<string> events, string prefix)
    : StepListener
{
    private readonly ConcurrentQueue<StepInfo> _asked = new();
    private readonly ConcurrentQueue<StepInfo> _selected = new();

    public Recording(Func<StepInfo, bool> select) : this(select, new(), "") { }

    public IReadOnlyCollection<StepInfo> Asked => _asked;

    public IReadOnlyCollection<StepInfo> Selected => _selected;

    public string[] Events => [.. events];

    public override bool CanHandle(StepInfo step)
    {
        _asked.Enqueue(step);
        return select(step);
    }

    public override IDisposable Execute(StepInfo step)
    {
        _selected.Enqueue(step);
        Add("start " + step.Name);
        return new Scope(this, step, new Activity(prefix + step.Name).Start());
    }

    public override void StepError(StepInfo step, Failure failure)
        => Add($"failed {step.Name} {failure.Type.Name} in {Activity.Current?.OperationName}");

    public override void StepError(StepInfo step, Exception exception)
        => Add($"threw {step.Name} {exception.GetType().Name} in {Activity.Current?.OperationName}");

    public override void StepCanceled(StepInfo step)
        => Add($"canceled {step.Name} in {Activity.Current?.OperationName}");

    public static Recording Of<TStep>() => new(step => step.Type == typeof(TStep));

    private void Add(string entry) => events.Enqueue(prefix + entry);

    private sealed class Scope(Recording owner, StepInfo step, Activity activity) : IDisposable
    {
        public void Dispose()
        {
            activity.Dispose();
            owner.Add("end " + step.Name);
        }
    }
}

internal sealed class CancelingListener(CancellationTokenSource caller) : StepListener
{
    public override bool CanHandle(StepInfo step) => true;

    public override IDisposable Execute(StepInfo step)
    {
        caller.Cancel();
        return EmptyScope;
    }
}

internal sealed class ListenerException(string member) : Exception(member);

internal sealed class ThrowingListener(string member, Type? step = null) : StepListener
{
    public int Disposed { get; private set; }

    public override bool CanHandle(StepInfo info) => info.Type == (step ?? typeof(ChargeObserved));

    public override IDisposable Execute(StepInfo info)
    {
        Throw("Execute");
        return new Scope(this);
    }

    public override void StepError(StepInfo info, Failure failure) => Throw("StepFailure");

    public override void StepError(StepInfo info, Exception exception) => Throw("StepException");

    public override void StepCanceled(StepInfo info) => Throw("StepCanceled");

    private void Throw(string current)
    {
        if (current == member)
        {
            throw new ListenerException(member);
        }
    }

    private sealed class Scope(ThrowingListener owner) : IDisposable
    {
        public void Dispose()
        {
            owner.Disposed++;
            owner.Throw("Dispose");
        }
    }
}

internal sealed record ObservedDecline(int Amount);

[Step]
internal readonly partial record struct ReadObserved(int Value)
{
    private Result<int> Execute() => Ok(Value);
}

[Step]
internal sealed partial record ChargeObserved(int Amount)
{
    private Result<int> Execute()
        => Amount < 0 ? Error(new ObservedDecline(Amount))
        : Amount == 99 ? throw new InvalidOperationException("The charge broke.") : Ok(Amount * 10);
}

[Step]
internal sealed partial record FlakyObserved(StrongBox<int> Attempts)
{
    private Result<int> Execute() => Attempts.Value++ == 0 ? Error(new ObservedDecline(0)) : Ok(1);
}

[Step]
internal sealed partial record WaitObserved(Task<int> Value)
{
    private async Task<int> Execute() => await Value;
}

[Step]
internal sealed partial record BlockObserved(TaskCompletionSource Entered)
{
    private async Task<int> Execute(CancellationToken cancellationToken)
    {
        Entered.SetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return 0;
    }
}

[Step]
internal sealed partial record CancelObserved(CancellationTokenSource Source, bool Throws)
{
    private Result<int> Execute(CancellationToken cancellationToken)
    {
        Source.Cancel();
        if (Throws)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        return Ok(1);
    }
}

internal sealed class Rendezvous(int count)
{
    private readonly TaskCompletionSource _complete = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _missing = count;

    public Task ArriveAsync()
    {
        if (Interlocked.Decrement(ref _missing) == 0)
        {
            _complete.SetResult();
        }

        return _complete.Task;
    }
}

[Step]
internal sealed partial record HoldObserved(int Item, Rendezvous Rendezvous)
{
    private async Task<int> Execute()
    {
        await Rendezvous.ArriveAsync();
        return Item * 10;
    }
}

[Step]
internal sealed partial record ObservedCheckout(int Id)
{
    private IStep<int> Execute()
        => from value in new ReadObserved(Id)
           from paid in new ChargeObserved(value)
           select paid;
}

[Step]
internal sealed partial record ThrowObserved
{
    private async Task<int> Execute()
    {
        await Task.Yield();
        throw new InvalidOperationException("The step broke.");
    }
}

[Step]
internal sealed partial record CallsThrowObserved
{
    private IStep<int> Execute() => new ThrowObserved();
}

[Step]
internal sealed partial record OnlyCharges(int Amount)
{
    private IStep<int> Execute() => new ChargeObserved(Amount);
}

[Step]
internal sealed partial record WrappedCharge(int Amount)
{
    private IStep<int> Execute() => new ChargeObserved(Amount).Timeout(TimeSpan.FromMinutes(1)).AuditObserved(7);
}

internal static partial class Audits
{
    [Step]
    internal sealed partial record NotifyObserved
    {
        private Result<Unit> Execute() => Ok();
    }
}

[Step]
internal sealed partial record EachCharged
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(new[] { 1, 2 }, amount => new ChargeObserved(amount));
}

[Step]
internal sealed partial record NotifiedAfter
{
    private IStep<int> Execute() => new ReadObserved(1).Finally(Audits.NotifyObserved());
}

[Step]
internal sealed partial record UsedCharge
{
    private IStep<int> Execute()
        => Using(new ReadObserved(1), value => new ChargeObserved(value), _ => Audits.NotifyObserved());
}

[Step]
internal sealed partial record ProvidedCharge
{
    private IStep<int> Execute() => Provide(new ChargeObserved(1), "resource");
}

[Step]
internal sealed partial record RecoveredCharge
{
    private IStep<int> Execute()
        => new ChargeObserved(-1).OrElse(failure =>
            failure switch
            {
                ObservedDecline => new ReadObserved(7),
                _ => failure
            }
        );
}

[Step]
internal sealed partial record ChosenCharge(bool Pick)
{
    private IStep<int> Execute() => Pick ? new ChargeObserved(1) : new ReadObserved(2);
}

internal static class Cancel
{
    public static int Now(CancellationTokenSource source)
    {
        source.Cancel();
        return 1;
    }
}

[Step]
internal sealed partial record CancelsForCharge(CancellationTokenSource Source)
{
    private IStep<int> Execute() => new ChargeObserved(Cancel.Now(Source));
}

[Step]
internal sealed partial record CancelsForWait(CancellationTokenSource Source)
{
    private IStep<int> Execute() => new WaitObserved(Task.FromResult(Cancel.Now(Source)));
}

[Step]
internal sealed partial record CancelsForCheckout(CancellationTokenSource Source)
{
    private IStep<int> Execute() => new ObservedCheckout(Cancel.Now(Source));
}

[Step]
internal sealed partial record CancelsForNestedCharge(CancellationTokenSource Source)
{
    private IStep<int> Execute() => new CancelsForCharge(Source);
}

[Step]
internal sealed partial record RetriedObserved(StrongBox<int> Attempts)
{
    private IStep<int> Execute() => new FlakyObserved(Attempts).Retry(On<ObservedDecline>(Recurs(2)));
}

[Step]
internal sealed partial record TimedObserved(int Amount)
{
    private IStep<int> Execute() => new ChargeObserved(Amount).Timeout(TimeSpan.FromMinutes(1));
}

[Step]
internal sealed partial record NextObserved(IStep<int> Next)
{
    private IStep<int> Execute() => Next.Map(value => value + 1);
}

[Step]
internal sealed partial record CountDownObserved(int Depth)
{
    private IStep<int> Execute()
        => new ReadObserved(Depth).Then(value =>
            value == 0 ? (IStep<int>)new ReadObserved(100) : Steps.CountDownObserved(value - 1)
        );
}

[Step]
internal sealed partial record BothObserved
{
    private IStep<(int, int)> Execute() => WhenAll(new ChargeObserved(1), new ChargeObserved(2));
}

[Step]
internal sealed partial record ValidatedCharges
{
    private IStep<int> Execute()
        => Validate(new ChargeObserved(-1), new OnlyCharges(2), Validate(new ReadObserved(1), new ChargeObserved(-3)))
            .Map((direct, linked, nested) => direct + linked + nested.Item2);
}

internal static partial class Audits
{
    [Step]
    internal sealed partial record AuditObserved<T>(IStep<T> Next, int Id)
    {
        private IStep<T> Execute() => from value in Next from audit in new ReadObserved(Id) select value;
    }
}

[Step]
internal sealed partial record WrappedObserved
{
    private IStep<int> Execute() => new ChargeObserved(1).AuditObserved(7);
}

[Step]
internal sealed partial record BuildsHandwritten(int Amount)
{
    private IStep<int> Execute() => new HandwrittenCharge(Amount);
}

[Step]
internal sealed partial record BuildsTwice
{
    private IStep<int> Execute()
        => from first in new HandwrittenCharge(1)
           from second in new HandwrittenCharge(first)
           select second;
}

[Step]
internal sealed partial record BuildsSyncTwice
{
    private IStep<int> Execute()
        => from first in new HandwrittenSyncCharge(1)
           from second in new HandwrittenSyncCharge(first)
           select second;
}

[Step]
internal sealed partial record PassesCharge
{
    private IStep<int> Execute() => new NextObserved(new ChargeObserved(3));
}

[Step]
internal sealed partial record PassesHandwritten
{
    private IStep<int> Execute() => new NextObserved(new HandwrittenCharge(2));
}

[Step]
internal sealed partial record CallsBlockObserved(TaskCompletionSource Entered)
{
    private IStep<int> Execute() => new BlockObserved(Entered);
}

[Step]
internal sealed partial record CallsWaitObserved(Task<int> Value)
{
    private IStep<int> Execute() => new WaitObserved(Value);
}

[Step]
internal sealed partial record CancelsThenCharges(CancellationTokenSource Source)
{
    private IStep<int> Execute()
        => from value in new CancelObserved(Source, false)
           from paid in new ChargeObserved(value)
           select paid;
}

internal sealed class HandwrittenCharge(int amount) : IStep<int>
{
    private static readonly Plan<HandwrittenCharge, int> s_plan = new(
        PlanNode.LeafAsync<HandwrittenCharge, int>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute(StepContext context) => new(Ok(amount));
}

internal sealed class HandwrittenSyncCharge(int amount) : IStep<int>
{
    private static readonly Plan<HandwrittenSyncCharge, int> s_plan = new(
        PlanNode.LeafAsync<HandwrittenSyncCharge, int>(
            static (ref step, context) => new(step.Execute(context)),
            CallContract.Empty,
            [],
            isSynchronous: true));

    IPlan<int> IStep<int>.Plan => s_plan;

    private Result<int> Execute(StepContext context) => Ok(amount);
}

internal sealed class OwnPlanCharge(int amount) : IStep<int>, IPlan<int>
{
    IPlan<int> IStep<int>.Plan => this;

    ValueTask<Result<int>> IPlan<int>.ExecuteAsync(StepRuntime runtime, IStep<int> step, StepContext context)
        => new(Ok(amount));
}

// A walk of a leaf plan keeps the ambient writes of the leaf to itself. A plan that its step's own entry runs
// lets them reach the caller, so the Write steps are marked.
internal sealed class HandwrittenWrite : IStep<int>
{
    private static readonly Plan<HandwrittenWrite, int> s_plan = new(
        PlanNode.LeafAsync<HandwrittenWrite, int>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []))
    {
        IsRunByStepEntry = true
    };

    IPlan<int> IStep<int>.Plan => s_plan;

    ValueTask<Result<int>> IStep<int>.RunAsync(StepContext context) => Execute(context);

    private ValueTask<Result<int>> Execute(StepContext context)
    {
        StepListenerTests.Ambient.Value = 5;
        return new(Ok(1));
    }
}

internal sealed class HandwrittenSyncWrite : IStep<int>
{
    private static readonly Plan<HandwrittenSyncWrite, int> s_plan = new(
        PlanNode.LeafAsync<HandwrittenSyncWrite, int>(
            static (ref step, context) => new(step.Execute(context)),
            CallContract.Empty,
            [],
            isSynchronous: true))
    {
        IsRunByStepEntry = true
    };

    IPlan<int> IStep<int>.Plan => s_plan;

    ValueTask<Result<int>> IStep<int>.RunAsync(StepContext context) => new(Execute(context));

    private Result<int> Execute(StepContext context)
    {
        StepListenerTests.Ambient.Value = 5;
        return Ok(1);
    }
}

internal sealed class HandwrittenPendingWrite(Task<int> value) : IStep<int>
{
    private static readonly Plan<HandwrittenPendingWrite, int> s_plan = new(
        PlanNode.LeafAsync<HandwrittenPendingWrite, int>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []))
    {
        IsRunByStepEntry = true
    };

    IPlan<int> IStep<int>.Plan => s_plan;

    ValueTask<Result<int>> IStep<int>.RunAsync(StepContext context) => Execute(context);

    private ValueTask<Result<int>> Execute(StepContext context)
    {
        StepListenerTests.Ambient.Value = 5;
        return new(CompleteAsync());
    }

    private async Task<Result<int>> CompleteAsync() => Ok(await value);
}

[Step]
internal sealed partial record ReadAmbient
{
    private Result<int> Execute() => Ok(StepListenerTests.Ambient.Value);
}

[Step]
internal sealed partial record NewWriteThenReads
{
    private IStep<int> Execute() => from written in new HandwrittenWrite() from value in new ReadAmbient() select value;
}

[Step]
internal sealed partial record NewSyncWriteThenReads
{
    private IStep<int> Execute()
        => from written in new HandwrittenSyncWrite()
           from value in new ReadAmbient()
           select value;
}

[Step]
internal sealed partial record RunsThenReads(IStep<int> Next)
{
    private IStep<int> Execute() => from written in Next from value in new ReadAmbient() select value;
}

// The roots of the plans that the tests build. Only those plans are run, never a root's own.
internal sealed record BuiltRoot : IStep<int>, IStep<(int, int)>
{
    IPlan<int> IStep<int>.Plan => throw new UnreachableException();

    IPlan<(int, int)> IStep<(int, int)>.Plan => throw new UnreachableException();
}

internal sealed record LoopRoot(Rendezvous Rendezvous) : IStep<ImmutableArray<int>>
{
    IPlan<ImmutableArray<int>> IStep<ImmutableArray<int>>.Plan => throw new UnreachableException();
}

// A plan whose call knows the step type and whose factory cancels the token.
internal sealed class FactoryCancels(CancellationTokenSource source) : IStep<int>
{
    private static readonly Plan<FactoryCancels, int> s_plan = new(
        PlanNode.CallAsync<FactoryCancels, CancellationProbe<int>, int>(static (ref root, _) => root.Cancel()));

    IPlan<int> IStep<int>.Plan => s_plan;

    private CancellationProbe<int> Cancel()
    {
        source.Cancel();
        return new(_ => Ok(17));
    }
}
