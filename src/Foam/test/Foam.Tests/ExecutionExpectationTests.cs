using System.Diagnostics;
using Foam.Testing;
using Foam.Tests.ExecutionExpectations;
using Foam.Tests.Projects;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class ExecutionExpectationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task RunAsync_Should_MatchTheWalk_When_CancellationReachesTypedRecovery(int cancelAfter)
    {
        // arrange
        using var compiled = new CancellationTokenSource();
        using var walked = new CancellationTokenSource();
        var runs = new Queue<CancellationTokenSource>([compiled, walked]);

        // act
        var report = await PlanParity.CompareAsync(RecoverLookup.Plan, () =>
        {
            var source = runs.Dequeue();
            if (cancelAfter == 0)
            {
                source.Cancel();
            }
            var trace = new ExecutionTrace
            {
                OnEvent = count =>
                {
                    if (count == cancelAfter)
                    {
                        source.Cancel();
                    }
                }
            };
            return new(new RecoverLookup(trace, LookupOutcome.Missing, RecoveryOutcome.Recovered),
                StepRuntime.Default.CreateContext(cancellationToken: source.Token))
            {
                EventSnapshot = () => trace.Calls,
                ExceptionIdentity = error => error is OperationCanceledException canceled
                    && canceled.CancellationToken == source.Token ? "request cancellation" : null
            };
        });

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
    }

    [Theory]
    [InlineData("fluent")]
    [InlineData("query")]
    public async Task RunAsync_Should_KeepAmbientWritesVisible_When_SynchronousStepsShareAPlan(string style)
    {
        // arrange
        var trace = new ExecutionTrace();
        IStep<int> plan = style switch
        {
            "fluent" => new AmbientWithMethods(trace),
            "query" => new AmbientWithQuery(trace),
            _ => throw new UnreachableException()
        };

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.True(result.IsOk);
        Assert.Equal(999, result.Value);
        Assert.Equal(0, trace.Ambient.Value);
        Assert.Equal(["seed(4):0", "set(4):7", "read(4):999"], trace.Calls);

        if (style == "fluent")
        {
            await CheckParity(AmbientWithMethods.Plan, trace => new AmbientWithMethods(trace));
        }
        else
        {
            await CheckParity(AmbientWithQuery.Plan, trace => new AmbientWithQuery(trace));
        }
    }

    [Theory]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_PreservesAmbientReadsAcrossComposedChildren(string style, bool suspend)
    {
        var trace = new ExecutionTrace();
        using var request = new CancellationTokenSource();
        var reads = new ReadService(trace, request, Timing(suspend), ReadOutcome.Success);
        var plan = CreateReadPlan(style, trace);

        var result = await CompleteRead(TestExecutor.ExecuteAsync(plan, reads, request.Token), reads);

        Assert.True(result.IsOk);
        Assert.Equal(new Item(4), result.Value);
        Assert.Same(trace.Item, result.Value);
        Assert.Equal(0, trace.Ambient.Value);
        Assert.Equal(
            ["build read(4):0", "read(4):0", "build check(4):0", "check(4):0", "build finish(4):0", "finish(4):0"],
            trace.Calls);

        await CheckReadParity(style, Timing(suspend), ReadOutcome.Success);
    }

    [Fact]
    public async Task RunAsync_ConsumesTheSuppliedSuspendedReadOnce()
    {
        var trace = new ExecutionTrace();
        using var request = new CancellationTokenSource();
        var reads = new ReadService(trace, request, ReadTiming.Suspended, ReadOutcome.Success);
        IStep<Item> plan = new FinishSuppliedRead(new SuppliedRead(), trace);

        var pending = TestExecutor.ExecuteAsync(plan, reads, request.Token);
        var source = Assert.IsType<PendingRead>(reads.Pending);
        Assert.False(pending.IsCompleted);
        Assert.Equal(["read(4):0"], trace.Calls);
        source.Complete();
        var result = await pending;

        Assert.True(result.IsOk);
        Assert.Equal(new Item(4), result.Value);
        Assert.Same(trace.Item, result.Value);
        Assert.Equal((1, 1), (source.Registrations, source.Consumptions));
        Assert.Equal(["read(4):0", "finish(4):7"], trace.Calls);

        using var compiledToken = new CancellationTokenSource();
        using var walkedToken = new CancellationTokenSource();
        var tokens = new Queue<CancellationTokenSource>([compiledToken, walkedToken]);
        var probes = new List<ReadService>();
        var report = await PlanParity.CompareAsync(FinishSuppliedRead.Plan, () =>
        {
            var trace = new ExecutionTrace();
            var parityToken = tokens.Dequeue();
            var reads = new ReadService(trace, parityToken, ReadTiming.Suspended, ReadOutcome.Success);
            probes.Add(reads);
            return ReadProbe(new FinishSuppliedRead(new SuppliedRead(), trace), reads, parityToken.Token);
        });
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.All(probes, reads => Assert.Equal((1, 1), (reads.Pending!.Registrations, reads.Pending.Consumptions)));
    }

    [Theory]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_PreservesTheDeclaredTagForADerivedError(string style, bool suspend)
    {
        var trace = new ExecutionTrace();
        using var request = new CancellationTokenSource();
        var reads = new ReadService(trace, request, Timing(suspend), ReadOutcome.Rejected);
        var plan = CreateReadPlan(style, trace);

        var result = await CompleteRead(TestExecutor.ExecuteAsync(plan, reads, request.Token), reads);

        Assert.False(result.IsOk);
        Assert.Equal(typeof(ItemMissing), result.Error.Type);
        Assert.Equal(new MissingDetail(4), result.Error.Value);
        Assert.Same(trace.Missing, result.Error.Value);
        Assert.Equal(["build read(4):0", "read(4):0", "build check(4):0", "check(4):0"], trace.Calls);

        await CheckReadParity(style, Timing(suspend), ReadOutcome.Rejected);
    }

    [Theory]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_PropagatesTheOriginalReadException(string style, bool suspend)
    {
        var trace = new ExecutionTrace();
        using var request = new CancellationTokenSource();
        var reads = new ReadService(trace, request, Timing(suspend), ReadOutcome.Faulted);
        var plan = CreateReadPlan(style, trace);

        var fault = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CompleteRead(TestExecutor.ExecuteAsync(plan, reads, request.Token), reads)
        );

        Assert.Same(trace.ReadFault, fault);
        Assert.Equal("Read failed.", fault.Message);
        Assert.Equal(["build read(4):0", "read(4):0"], trace.Calls);

        await CheckReadParity(style, Timing(suspend), ReadOutcome.Faulted);
    }

    [Theory]
    [InlineData("operators", false)]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("operators", true)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_ReturnsTheDeclaredConflictWhenSaveRejects(string style, bool suspend)
    {
        var store = new Store { Suspend = suspend, Conflict = true };
        var plan = CreateRenamePlan(style);

        var result = await TestExecutor.ExecuteAsync(plan, store, TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.Equal(typeof(Conflict), result.Error.Type);
        Assert.Equal(new Conflict(), result.Error.Value);
        Assert.Equal(["lookup", "check", "rename", "save"], store.Log);

        await CheckRenameParity(style, () => new Store { Suspend = suspend, Conflict = true });
    }

    [Theory]
    [InlineData("operators", false)]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("operators", true)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_PropagatesTheRenameExceptionBeforeSave(string style, bool suspend)
    {
        var store = new Store { Suspend = suspend, ThrowOnRename = true };
        var plan = CreateRenamePlan(style);

        var fault = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(plan, store, TestContext.Current.CancellationToken)
        );

        Assert.Equal("Rename failed.", fault.Message);
        Assert.Equal(["lookup", "check", "rename"], store.Log);

        await CheckRenameParity(style, () => new Store { Suspend = suspend, ThrowOnRename = true, RenameFault = fault });
    }

    [Theory]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_PreservesTheReadCancellationExceptionAndToken(string style, bool suspend)
    {
        var trace = new ExecutionTrace();
        using var request = new CancellationTokenSource();
        var reads = new ReadService(trace, request, Timing(suspend), ReadOutcome.Canceled);
        var plan = CreateReadPlan(style, trace);

        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await CompleteRead(TestExecutor.ExecuteAsync(plan, reads, request.Token), reads)
        );

        Assert.Same(reads.Cancellation, canceled);
        Assert.Equal(request.Token, canceled.CancellationToken);
        Assert.Equal("Read canceled.", canceled.Message);
        Assert.Equal(["build read(4):0", "read(4):0"], trace.Calls);

        await CheckReadParity(style, Timing(suspend), ReadOutcome.Canceled);
    }

    [Theory]
    [InlineData("fluent")]
    [InlineData("query")]
    public async Task RunAsync_SkipsTheCheckWhenReadReturnsAfterCancellation(string style)
    {
        var trace = new ExecutionTrace();
        using var request = new CancellationTokenSource();
        var reads = new ReadService(trace, request, ReadTiming.Suspended, ReadOutcome.ReturnsAfterCancellation);
        var plan = CreateReadPlan(style, trace);

        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await CompleteRead(TestExecutor.ExecuteAsync(plan, reads, request.Token), reads)
        );

        Assert.Equal(request.Token, canceled.CancellationToken);
        Assert.Equal(["build read(4):0", "read(4):0"], trace.Calls);

        await CheckReadParity(style, ReadTiming.Suspended, ReadOutcome.ReturnsAfterCancellation);
    }

    [Theory]
    [InlineData("fluent", ReadOutcome.Success)]
    [InlineData("query", ReadOutcome.Success)]
    [InlineData("fluent", ReadOutcome.Rejected)]
    [InlineData("fluent", ReadOutcome.Faulted)]
    [InlineData("query", ReadOutcome.Canceled)]
    public async Task RunAsync_PreservesOutcomeAndCallOrderWhenAReadSuspends(string style, ReadOutcome outcome)
    {
        var trace = new ExecutionTrace();
        using var request = new CancellationTokenSource();
        var reads = new ReadService(trace, request, ReadTiming.Suspended, outcome);
        var plan = CreateReadPlan(style, trace);
        Result<Item> result = default;

        var error = await Record.ExceptionAsync(async () =>
        {
            result = await CompleteRead(TestExecutor.ExecuteAsync(plan, reads, request.Token), reads);
        });

        switch (outcome)
        {
            case ReadOutcome.Success:
                Assert.Null(error);
                Assert.True(result.IsOk);
                Assert.Equal(new Item(4), result.Value);
                Assert.Equal(["build read(4):0", "read(4):0", "build check(4):0", "check(4):0",
                    "build finish(4):0", "finish(4):0"], trace.Calls);
                break;
            case ReadOutcome.Rejected:
                Assert.Null(error);
                Assert.False(result.IsOk);
                Assert.Equal(typeof(ItemMissing), result.Error.Type);
                Assert.Equal(new MissingDetail(4), result.Error.Value);
                Assert.Equal(["build read(4):0", "read(4):0", "build check(4):0", "check(4):0"], trace.Calls);
                break;
            case ReadOutcome.Faulted:
                Assert.IsType<InvalidOperationException>(error);
                Assert.Equal(["build read(4):0", "read(4):0"], trace.Calls);
                break;
            case ReadOutcome.Canceled:
                Assert.IsType<OperationCanceledException>(error);
                Assert.Equal(["build read(4):0", "read(4):0"], trace.Calls);
                break;
        }

        await CheckReadParity(style, ReadTiming.Suspended, outcome);
    }

    [Fact]
    public async Task RunAsync_SkipsTypedRecoveryForSuccess()
    {
        var trace = new ExecutionTrace();
        IStep<Item?> plan = new RecoverLookup(trace, LookupOutcome.Found, RecoveryOutcome.Recovered);

        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsOk);
        Assert.Equal(new Item(4), result.Value);
        Assert.Same(trace.Item, result.Value);
        Assert.Equal(["build primary(4):0", "lookup(4):0"], trace.Calls);

        await CheckParity(RecoverLookup.Plan, trace => new RecoverLookup(trace, LookupOutcome.Found, RecoveryOutcome.Recovered));
    }

    [Fact]
    public async Task RunAsync_Should_Recover_When_AnArmMatchesADerivedError()
    {
        // arrange
        var trace = new ExecutionTrace();
        IStep<Item?> plan = new RecoverLookup(trace, LookupOutcome.DerivedTag, RecoveryOutcome.Recovered);

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.True(result.IsOk);
        Assert.Same(trace.Missing, trace.RecoveryInput);
        Assert.Null(result.Value);
        Assert.Equal(["build primary(4):0", "lookup(4):0", "build recovery(4):0", "recover(4):0"], trace.Calls);

        await CheckParity(RecoverLookup.Plan, trace => new RecoverLookup(trace, LookupOutcome.DerivedTag, RecoveryOutcome.Recovered));
    }

    [Fact]
    public async Task RunAsync_ReturnsTheSuccessfulTypedRecoveryOutcome()
    {
        var trace = new ExecutionTrace();
        IStep<Item?> plan = new RecoverLookup(trace, LookupOutcome.Missing, RecoveryOutcome.Recovered);

        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsOk);
        Assert.Null(result.Value);
        Assert.Same(trace.Missing, trace.RecoveryInput);
        Assert.Equal(["build primary(4):0", "lookup(4):0", "build recovery(4):0", "recover(4):0"], trace.Calls);

        await CheckParity(RecoverLookup.Plan, trace => new RecoverLookup(trace, LookupOutcome.Missing, RecoveryOutcome.Recovered));
    }

    [Fact]
    public async Task RunAsync_ReturnsTheRejectedTypedRecoveryOutcome()
    {
        var trace = new ExecutionTrace();
        IStep<Item?> plan = new RecoverLookup(trace, LookupOutcome.Missing, RecoveryOutcome.Rejected);

        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.Equal(typeof(RecoveryDenied), result.Error.Type);
        Assert.Equal(new RecoveryDenied(4), result.Error.Value);
        Assert.Same(trace.Denied, result.Error.Value);
        Assert.Same(trace.Missing, trace.RecoveryInput);
        Assert.Equal(["build primary(4):0", "lookup(4):0", "build recovery(4):0", "recover(4):0"], trace.Calls);

        await CheckParity(RecoverLookup.Plan, trace => new RecoverLookup(trace, LookupOutcome.Missing, RecoveryOutcome.Rejected));
    }

    [Fact]
    public async Task RunAsync_ConstructsBothEagerOperandsBeforeRunningEither()
    {
        var trace = new ExecutionTrace();
        IStep<Item?> plan = new EagerLookup(trace, LookupOutcome.Found);

        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsOk);
        Assert.Equal(new Item(4), result.Value);
        Assert.Same(trace.Item, result.Value);
        Assert.Equal(["build primary(4):0", "build secondary(7):0", "lookup(4):0", "lookup(7):0"], trace.Calls);

        await CheckParity(EagerLookup.Plan, trace => new EagerLookup(trace, LookupOutcome.Found));
    }

    [Fact]
    public async Task RunAsync_ConstructsTheSecondEagerOperandEvenWhenTheFirstRejects()
    {
        var trace = new ExecutionTrace();
        IStep<Item?> plan = new EagerLookup(trace, LookupOutcome.Missing);

        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.Equal(typeof(ItemMissing), result.Error.Type);
        Assert.Equal(new MissingDetail(4), result.Error.Value);
        Assert.Same(trace.Missing, result.Error.Value);
        Assert.Equal(["build primary(4):0", "build secondary(7):0", "lookup(4):0"], trace.Calls);

        await CheckParity(EagerLookup.Plan, trace => new EagerLookup(trace, LookupOutcome.Missing));
    }

    [Fact]
    public async Task RunAsync_PropagatesAnEagerConstructionFaultBeforeExecutingOperands()
    {
        var trace = new ExecutionTrace
        {
            SecondaryFault = new InvalidOperationException("Secondary construction failed.")
        };
        IStep<Item?> plan = new EagerLookup(trace, LookupOutcome.Found);

        var fault = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
        );

        Assert.Same(trace.SecondaryFault, fault);
        Assert.Equal("Secondary construction failed.", fault.Message);
        Assert.Equal(["build primary(4):0", "build secondary(7):0"], trace.Calls);

        await CheckParity(EagerLookup.Plan, trace => new EagerLookup(trace, LookupOutcome.Found),
            () => new ExecutionTrace { SecondaryFault = fault });
    }

    [Fact]
    public async Task RunAsync_LeavesTheThrowingArmUnbuiltAfterPlanInspection()
    {
        var trace = new ExecutionTrace
        {
            SecondaryFault = new InvalidOperationException("Secondary construction failed.")
        };
        IStep<Item?> plan = new ConditionalLookup(trace, 4);

        var root = ConditionalLookup.Plan.Root;
        Assert.Empty(trace.Calls);
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PlanNodeType.Conditional, root.NodeType);
        Assert.True(result.IsOk);
        Assert.Equal(new Item(4), result.Value);
        Assert.Same(trace.Item, result.Value);
        Assert.Equal(["build primary(4):0", "lookup(4):0"], trace.Calls);

        await CheckParity(ConditionalLookup.Plan, trace => new ConditionalLookup(trace, 4),
            () => new ExecutionTrace { SecondaryFault = trace.SecondaryFault });
    }

    [Fact]
    public async Task RunAsync_Should_UseSharedState_When_TheSameReadonlyStepRunsRepeatedly()
    {
        var trace = new ExecutionTrace();
        var counter = new VisitCounter();
        IStep<int> plan = new SharedReceiver(trace, counter);
        var executor = new StepExecutor();

        var first = await executor.ExecuteAsync(plan, TestContext.Current.CancellationToken);
        var second = await executor.ExecuteAsync(plan, TestContext.Current.CancellationToken);
        var third = await executor.ExecuteAsync(plan, TestContext.Current.CancellationToken);

        Assert.True(first.IsOk && second.IsOk && third.IsOk);
        Assert.Equal((0, 1, 2), (first.Value, second.Value, third.Value));
        Assert.Equal(3, counter.Count);
        Assert.Equal([
            "read(0):0", "build continue(0):0", "continue(0):0",
            "read(1):0", "build continue(1):0", "continue(1):0",
            "read(2):0", "build continue(2):0", "continue(2):0"], trace.Calls);

        await CheckParity(SharedReceiver.Plan, trace => new SharedReceiver(trace, new VisitCounter()));
    }

    [Fact]
    public async Task RunAsync_SelectsTheOuterRangeVariableInsteadOfTheLastValue()
    {
        var trace = new ExecutionTrace();
        IStep<int> plan = new SelectOuterRangeVariable(trace);

        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsOk);
        Assert.Equal(11, result.Value);
        Assert.Equal(["outer(11):0", "first(12):0", "last(14):0"], trace.Calls);

        await CheckParity(SelectOuterRangeVariable.Plan, trace => new SelectOuterRangeVariable(trace));
    }

    private static Task CheckParity<TRoot, TResult>(
        Plan<TRoot, TResult> plan, Func<ExecutionTrace, TRoot> create) where TRoot : IStep<TResult>
        => CheckParity(plan, create, static () => new ExecutionTrace());

    private static async Task CheckParity<TRoot, TResult>(
        Plan<TRoot, TResult> plan, Func<ExecutionTrace, TRoot> create, Func<ExecutionTrace> createTrace)
        where TRoot : IStep<TResult>
    {
        var report = await PlanParity.CompareAsync(plan, () =>
        {
            var trace = createTrace();
            return new(create(trace), Context())
            {
                EventSnapshot = () => trace.Calls,
                ValueIdentity = trace.Identity,
                CallerAmbientSnapshot = () => trace.Ambient.Value
            };
        });
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
    }

    private static async Task CheckReadParity(string style, ReadTiming timing, ReadOutcome outcome)
    {
        using var original = new CancellationTokenSource();
        using var stripped = new CancellationTokenSource();
        var tokens = new Queue<CancellationTokenSource>([original, stripped]);
        var report = style == "fluent"
            ? await Compare(ReadWithMethods.Plan, trace => new ReadWithMethods(trace))
            : await Compare(ReadWithQuery.Plan, trace => new ReadWithQuery(trace));
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();

        ValueTask<PlanParityReport> Compare<TRoot>(Plan<TRoot, Item> plan, Func<ExecutionTrace, TRoot> create)
            where TRoot : IStep<Item>
            => PlanParity.CompareAsync(plan, () =>
            {
                var trace = new ExecutionTrace();
                var request = tokens.Dequeue();
                var reads = new ReadService(trace, request, timing, outcome);
                return ReadProbe(create(trace), reads, request.Token);
            });
    }

    private static PlanExecutionProbe<TRoot> ReadProbe<TRoot>(TRoot root, ReadService reads, CancellationToken token)
        => new(root, Context(reads, token))
        {
            EventSnapshot = () => reads.Trace.Calls,
            ValueIdentity = reads.Trace.Identity,
            CallerAmbientSnapshot = () => reads.Trace.Ambient.Value,
            CompareCompletionAtReturn = true,
            TaskDriver = _ => reads.Pending?.Complete(),
            ExceptionIdentity = exception =>
                ReferenceEquals(exception, reads.Trace.ReadFault) ? "read fault" :
                ReferenceEquals(exception, reads.Cancellation) ? "read cancellation" :
                reads.Outcome == ReadOutcome.ReturnsAfterCancellation && exception is OperationCanceledException
                    ? "cancellation admission" : null
        };

    private static async Task CheckRenameParity(string style, Func<Store> createStore)
    {
        var report = style switch
        {
            "operators" => await Compare(RenameWithOperators.Plan, new RenameWithOperators(1, "Next")),
            "fluent" => await Compare(RenameWithMethods.Plan, new RenameWithMethods(1, "Next")),
            "query" => await Compare(RenameWithLinq.Plan, new RenameWithLinq(1, "Next")),
            _ => throw new UnreachableException()
        };
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();

        ValueTask<PlanParityReport> Compare<TRoot>(Plan<TRoot, Project> plan, TRoot root) where TRoot : IStep<Project>
            => PlanParity.CompareAsync(plan, () =>
            {
                var store = createStore();
                return new(root, Context(store, TestContext.Current.CancellationToken))
                {
                    EventSnapshot = () => store.Log,
                    ValueIdentity = value => ReferenceEquals(value, store.ConflictPayload) ? "conflict" : null
                };
            });
    }

    private static StepContext Context()
        => StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken);

    private static StepContext Context(IServiceProvider services, CancellationToken cancellationToken)
        => StepRuntime.Default.CreateContext(services, cancellationToken);

    private static ReadTiming Timing(bool suspend) => suspend ? ReadTiming.Suspended : ReadTiming.Inline;

    private static IStep<Item> CreateReadPlan(string style, ExecutionTrace trace) => style switch
    {
        "fluent" => new ReadWithMethods(trace),
        "query" => new ReadWithQuery(trace),
        _ => throw new UnreachableException()
    };

    private static IStep<Project> CreateRenamePlan(string style) => style switch
    {
        "operators" => new RenameWithOperators(1, "Next"),
        "fluent" => new RenameWithMethods(1, "Next"),
        "query" => new RenameWithLinq(1, "Next"),
        _ => throw new UnreachableException()
    };

    private static ValueTask<Result<Item>> CompleteRead(ValueTask<Result<Item>> pending, ReadService reads)
    {
        reads.Pending?.Complete();
        return pending;
    }
}
