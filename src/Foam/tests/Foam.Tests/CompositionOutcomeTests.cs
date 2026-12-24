using Foam.Tests.ExecutionParity;
using Foam.Tests.Projects;
using static Foam.Flow;

namespace Foam.Tests;

public class CompositionOutcomeTests
{
    [Theory]
    [InlineData("fluent")]
    [InlineData("query")]
    public async Task RunAsync_Should_RestoreOnlyTheCallerAmbientState_When_AllLeavesCompleteSynchronously(string style)
    {
        // arrange
        var probe = new ParityProbe();
        IStep<int> plan = style switch
        {
            "fluent" => new SynchronousAmbientWithMethods(probe),
            "query" => new SynchronousAmbientWithLinq(probe),
            _ => throw new ArgumentOutOfRangeException(nameof(style))
        };

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.Equal((true, 999, 0), (run.Result.IsOk, run.Result.Value, run.CallerAmbient));
        Assert.Equal(["seed(4):0", "set(4):7", "read(4):999"], run.Events);

    }

    [Theory]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_Should_PreserveAmbientReads_When_AComposedChildCompletes(string style, bool suspend)
    {
        // arrange
        var probe = new ParityProbe { SuspendRead = suspend };
        var plan = CreatePlan(style, probe);

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.Same(probe.Value, run.Result.Value);
        Assert.Equal(
            ["build read(4):0", "read(4):0", "build check(4):0", "check(4):0", "build finish(4):0", "finish(4):0"],
            run.Events);
    }

    [Fact]
    public async Task RunAsync_Should_ConsumeAReadOnce_When_TheSuppliedChildSuspends()
    {
        // arrange
        var probe = new ParityProbe { SuspendRead = true };
        var plan = new SuppliedReadParity(new SuppliedParityRead());

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.Equal(["read(4):0"], run.EventsBeforeResume);
        Assert.Same(probe.Value, run.Result.Value);

        Assert.Equal((1, 1), run.ReadAwait);
    }

    [Theory]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_Should_PreserveTheDeclaredTag_When_AChildRejectsWithADerivedError(
        string style, bool suspend)
    {
        // arrange
        var probe = new ParityProbe { RejectCheck = true, SuspendRead = suspend };
        var plan = CreatePlan(style, probe);

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.False(run.Result.IsOk);
        Assert.Equal(typeof(ParityMissing), run.Result.Error.Type);
        Assert.Same(probe.Missing, run.Result.Error.Value);
        Assert.Equal(["build read(4):0", "read(4):0", "build check(4):0", "check(4):0"], run.Events);

    }

    [Theory]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_Should_PropagateTheOriginalException_When_AReadFaults(string style, bool suspend)
    {
        // arrange
        var probe = new ParityProbe { FaultRead = true, SuspendRead = suspend };
        var plan = CreatePlan(style, probe);

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.Same(probe.Fault, run.Exception);
        Assert.Equal("Read failed.", run.Exception!.Message);
        Assert.Equal(["build read(4):0", "read(4):0"], run.Events);

    }

    [Theory]
    [InlineData("operators", false)]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("operators", true)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_Should_ReturnTheDeclaredConflict_When_SaveRejectsAfterRename(string style, bool suspend)
    {
        // arrange
        var plan = CreateRenamePlan(style);

        // act
        var run = await RunRenameAsync(plan, () => new Store { Suspend = suspend, Conflict = true });

        // assert
        Assert.Null(run.Exception);
        Assert.Equal((false, typeof(Conflict), new Conflict()),
            (run.Result.IsOk, run.Result.Error.Type, run.Result.Error.Value));
        Assert.Equal(["lookup", "check", "rename", "save"], run.Calls);

    }

    [Theory]
    [InlineData("operators", false)]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("operators", true)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_Should_PropagateTheFaultBeforeSave_When_RenameThrows(string style, bool suspend)
    {
        // arrange
        var plan = CreateRenamePlan(style);

        // act
        var run = await RunRenameAsync(plan, () => new Store { Suspend = suspend, ThrowOnRename = true });

        // assert
        Assert.Equal((typeof(InvalidOperationException), "Rename failed."),
            (run.Exception?.GetType(), run.Exception?.Message));
        Assert.Equal(["lookup", "check", "rename"], run.Calls);

    }

    [Theory]
    [InlineData("fluent", false)]
    [InlineData("query", false)]
    [InlineData("fluent", true)]
    [InlineData("query", true)]
    public async Task RunAsync_Should_PreserveCancellationIdentity_When_AReadAcknowledgesCancellation(
        string style, bool suspend)
    {
        // arrange
        var probe = new ParityProbe { CancelRead = true, SuspendRead = suspend };
        var plan = CreatePlan(style, probe);

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        var canceled = Assert.IsType<OperationCanceledException>(run.Exception);
        Assert.Equal((run.RequestToken, "Read canceled."), (canceled.CancellationToken, canceled.Message));
        Assert.Same(run.ReadCancellation, canceled);
        Assert.Equal(["build read(4):0", "read(4):0"], run.Events);

    }

    [Theory]
    [InlineData("fluent")]
    [InlineData("query")]
    public async Task RunAsync_Should_SkipTheNextCheck_When_TheReadReturnsAfterCancellation(string style)
    {
        // arrange
        var probe = new ParityProbe { CancelAfterRead = true, SuspendRead = true };
        var plan = CreatePlan(style, probe);

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        var canceled = Assert.IsType<OperationCanceledException>(run.Exception, exactMatch: false);
        Assert.Equal(run.RequestToken, canceled.CancellationToken);
        Assert.Equal(["build read(4):0", "read(4):0"], run.Events);

    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_UsePatternMatching_When_RecoveryReceivesADerivedError(bool isMissing)
    {
        // arrange
        var probe = new ParityProbe();
        var plan = new TypedRecoveryParity(probe, isMissing, UseDerivedTag: true, RejectRecovery: false);

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.True(run.Result.IsOk);
        if (!isMissing)
        {
            Assert.Same(probe.Value, run.Result.Value);
            Assert.Equal(["build primary(4):0", "lookup(4):0"], run.Events);
        }
        else
        {
            Assert.Null(run.Result.Value);
            Assert.Same(probe.Missing, run.RecoveryInput);
            Assert.Equal(["build primary(4):0", "lookup(4):0", "build recovery(4):0", "recover(4):0"], run.Events);
        }

    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_PreserveTheHandlerOutcome_When_TheDeclaredTagMatches(bool rejectRecovery)
    {
        // arrange
        var probe = new ParityProbe();
        var plan = new TypedRecoveryParity(probe,
            IsMissing: true, UseDerivedTag: false, RejectRecovery: rejectRecovery);

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.Equal((!rejectRecovery, rejectRecovery ? typeof(ParityDenied) : null),
            (run.Result.IsOk, run.Result.IsOk ? null : run.Result.Error.Type));
        Assert.Same(rejectRecovery ? probe.Denied : null, run.Result.IsOk ? run.Result.Value : run.Result.Error.Value);
        Assert.Same(probe.Missing, run.RecoveryInput);
        Assert.Equal(["build primary(4):0", "lookup(4):0", "build recovery(4):0", "recover(4):0"], run.Events);

    }

    [Theory]
    [InlineData(false, "build primary(4):0,build secondary(7):0,lookup(4):0,lookup(7):0")]
    [InlineData(true, "build primary(4):0,build secondary(7):0,lookup(4):0")]
    public async Task RunAsync_Should_ConstructBothOperands_When_TheSequenceIsEager(
        bool isMissing, string expectedEvents)
    {
        // arrange
        var probe = new ParityProbe();
        var plan = new EagerSequenceParity(probe, isMissing);
        object expected = isMissing ? probe.Missing : probe.Value;

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert

        Assert.Equal(!isMissing, run.Result.IsOk);
        Assert.Same(expected, run.Result.IsOk ? run.Result.Value : run.Result.Error.Value);
        Assert.Equal(expectedEvents.Split(','), run.Events);

    }

    [Fact]
    public async Task RunAsync_Should_SurfaceTheConstructionFault_When_AnEagerOperandThrows()
    {
        // arrange
        var probe = new ParityProbe { ThrowWhileBuildingSecondary = true };
        var plan = new EagerSequenceParity(probe, IsMissing: false);

        // act
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.Same(probe.ConstructionFault, run.Exception);
        Assert.Equal("Secondary construction failed.", run.Exception!.Message);
        Assert.Equal(["build primary(4):0", "build secondary(7):0"], run.Events);

    }

    [Fact]
    public async Task RunAsync_Should_LeaveTheThrowingArmUnbuilt_When_InspectionPrecedesTheSelectedArm()
    {
        // arrange
        var probe = new ParityProbe { ThrowWhileBuildingSecondary = true };
        var plan = new ConditionalParity(probe, UsePrimary: true);

        // act
        var root = ConditionalParity.Plan.Root;
        var previewEvents = probe.Events.ToArray();
        var run = await ExecuteAsync(plan, probe);

        // assert
        Assert.Equal(PlanNodeType.Conditional, root.NodeType);
        Assert.Empty(previewEvents);
        Assert.Same(probe.Value, run.Result.Value);
        Assert.Equal(["build primary(4):0", "lookup(4):0"], run.Events);

    }

    private static IStep<ParityValue> CreatePlan(string style, ParityProbe probe) => style switch
    {
        "fluent" => new FluentParity(probe),
        "query" => new QueryParity(probe),
        _ => throw new ArgumentOutOfRangeException(nameof(style))
    };

    private static IStep<Project> CreateRenamePlan(string style) => style switch
    {
        "operators" => new RenameWithOperators(1, "Next"),
        "fluent" => new RenameWithMethods(1, "Next"),
        "query" => new RenameWithLinq(1, "Next"),
        _ => throw new ArgumentOutOfRangeException(nameof(style))
    };

    private static async Task<RenameRun> RunRenameAsync(IStep<Project> plan, Func<Store> createStore)
    {
        var store = createStore();
        try
        {
            return new(
                await TestExecutor.ExecuteAsync(plan, store, TestContext.Current.CancellationToken),
                null,
                store.Log);
        }
        catch (Exception exception)
        {
            return new(default, exception, store.Log);
        }
    }

    private static async Task<ParityRun<TValue>> ExecuteAsync<TValue>(IStep<TValue> plan, ParityProbe probe)
    {
        using var request = new CancellationTokenSource();
        var services = new ParityServices(probe, request);
        Result<TValue> result = default;
        Exception? error = null;
        string[] beforeResume = [];
        try
        {
            var pending = TestExecutor.ExecuteAsync(plan, services, request.Token);
            if (services.PendingRead is { } read)
            {
                beforeResume = probe.Events.ToArray();
                read.Complete();
            }

            result = await pending;
        }
        catch (Exception exception)
        {
            error = exception;
        }

        var readAwait = services.PendingRead is { } source ? (source.Registrations, source.Consumptions) : (0, 0);
        return new(result, error, probe.Events.ToArray(), beforeResume, readAwait, request.Token,
            services.ReadCancellation, probe.RecoveryInput, probe.Ambient.Value);
    }

    private sealed record ParityRun<T>(
        Result<T> Outcome,
        Exception? Exception,
        string[] Events,
        string[] EventsBeforeResume,
        (int Registrations, int Consumptions) ReadAwait,
        CancellationToken RequestToken,
        OperationCanceledException? ReadCancellation,
        ParityMissing? RecoveryInput,
        int CallerAmbient)
    {
        public Result<T> Result => Exception is null
            ? Outcome
            : throw new InvalidOperationException("Execution did not return a result.", Exception);
    }

    private sealed record RenameRun(Result<Project> Result, Exception? Exception, List<string> Calls);
}
