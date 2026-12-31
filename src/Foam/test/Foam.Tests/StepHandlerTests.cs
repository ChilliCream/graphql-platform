using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Foam.Resilience;
using Foam.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;
using static Foam.Resilience.Schedule;
namespace Foam.Tests.StepHandling;

// Listeners and replacements together. Each case runs in the compiled method and in the walk of the same plan.
public sealed class StepHandlerTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task StackTrace_Should_KeepTheUserFrames_When_AListenerObservesEveryStep(bool compiled, bool suspends)
    {
        // arrange
        var listener = new Spy();

        // act
        var expected = await TraceAsync(StepRuntime.Default);
        var actual = await TraceAsync(new StepRuntime(listener));

        // assert
        Assert.Equal(expected, actual);
        Assert.Contains(nameof(FailToWrite), expected[0], StringComparison.Ordinal);
        Assert.Equal(compiled, expected.Any(line => line.Contains("SaveFaulty.RunAsync(", StringComparison.Ordinal)));
        Assert.Contains("start FailToWrite", listener.Events);

        // The run is one call site, so both traces end in the same frame of this method.
        async Task<string[]> TraceAsync(StepRuntime runtime)
        {
            var error = await Assert.ThrowsAsync<IOException>(() =>
                RunAsync(runtime, SaveFaulty.Plan, new SaveFaulty(suspends), compiled).AsTask()
            );
            return
            [
                .. error
                    .StackTrace!.Split('\n', StringSplitOptions.TrimEntries)
                    .Where(static line => line.StartsWith("at Foam.Tests.", StringComparison.Ordinal))
            ];
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Ambient_Should_ReadTheSameValues_When_AListenerObservesTheStepsBefore(
        bool compiled,
        bool suspends)
    {
        // arrange: the activity of the listener must not reach the step that reads.
        var listener = new Tracing(static step => step.Type != typeof(ReadAmbient));

        // act
        var expected = await ReadAsync(StepRuntime.Default);
        var actual = await ReadAsync(new StepRuntime(listener));

        // assert
        Assert.Equal(expected, actual);
        Assert.Equal("2, no activity", actual.Seen);
        Assert.Equal(suspends ? 2 : 1, listener.Started);

        async Task<(string Seen, int AfterCall, Activity? Activity)> ReadAsync(StepRuntime runtime)
        {
            Ambient.Value = 1;
            var seen = new List<string>();
            var release = new TaskCompletionSource();
            var pending = suspends
                ? RunAsync(runtime, WriteWaitRead.Plan, new WriteWaitRead(seen, release.Task), compiled)
                : RunAsync(runtime, WriteRead.Plan, new WriteRead(seen), compiled);
            var afterCall = (Ambient.Value, Activity.Current);
            release.SetResult();
            await pending;
            return (Assert.Single(seen), afterCall.Value, afterCall.Current);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_ReportTheOutcomeOfTheReplacement_When_AListenerObservesTheCall(bool compiled)
    {
        // arrange
        var listener = Spy.Of<ProjectCalls.CanWrite>();
        var denied = ProjectCalls.CanWrite.Replace(static (step, _) => new(new AccessDenied(step.Project.Id)));
        var runtime = new StepRuntime([listener], [denied]);

        // act
        var result = await RunAsync(runtime, RenameProject.Plan, new RenameProject(1, "Launch"), compiled);

        // assert
        Assert.Equal(new AccessDenied(1), result.Error.Value);
        Assert.Equal(
            ["start ProjectCalls.CanWrite", "failed ProjectCalls.CanWrite AccessDenied", "end ProjectCalls.CanWrite"],
            listener.Events);
    }

    // The handler of a call is composed once: the second run asks nobody.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_NestTheListenersAroundTheFirstReplacement_When_SeveralMatch(bool compiled)
    {
        // arrange
        var events = new ConcurrentQueue<string>();
        var first = new Spy(static step => step.Type == typeof(ProjectCalls.CanWrite), events, "first ");
        var second = new Spy(static step => step.Type == typeof(ProjectCalls.CanWrite), events, "second ");
        var runtime = new StepRuntime([first, second], [Allow("replacement"), Allow("other")]);

        // act
        await RunAsync(runtime, RenameProject.Plan, new RenameProject(1, "a"), compiled);
        var asked = first.Asked.Length;
        await RunAsync(runtime, RenameProject.Plan, new RenameProject(1, "a"), compiled);

        // assert
        string[] once =
        [
            "first start ProjectCalls.CanWrite",
            "second start ProjectCalls.CanWrite",
            "replacement",
            "second end ProjectCalls.CanWrite",
            "first end ProjectCalls.CanWrite"
        ];
        Assert.Equal([.. once, .. once], events);
        Assert.Equal(3, asked);
        Assert.Equal((asked, asked), (first.Asked.Length, second.Asked.Length));

        StepReplacement Allow(string name)
            => ProjectCalls.CanWrite.Replace(
                (_, _) =>
                {
                    events.Enqueue(name);
                    return new(ProjectCalls.CanWrite.Result.From(Ok()));
                });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_ObserveBothCalls_When_OnlyTheSecondIsReplaced(bool compiled)
    {
        // arrange
        var log = new CallLog();
        var second =
            ProjectCalls
                .GetProjectById.Replace(static async (_, _) => new Project(9, "Fake"))
                .In<ReadTwoProjects>(call: 2);

        // act
        var result = await RunAsync(
            new StepRuntime([log], [second]),
            ReadTwoProjects.Plan,
            new ReadTwoProjects(1, 2),
            compiled);

        // assert
        Assert.Equal("Draft Fake", result.Value);
        Assert.Equal([ProjectCalls.GetProjectById(1), ProjectCalls.GetProjectById(2)], log.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CanHandle_Should_NotBeAsked_When_TheBranchDoesNotRun(bool compiled)
    {
        // arrange
        var listener = new Spy();
        var runtime = new StepRuntime(listener);

        // act
        await RunAsync(runtime, SaveDraftOrThrow.Plan, new SaveDraftOrThrow(true), compiled);
        var asked = listener.Asked.Select(static step => step.Name).ToArray();
        await Assert.ThrowsAsync<IOException>(() =>
            RunAsync(runtime, SaveDraftOrThrow.Plan, new SaveDraftOrThrow(false), compiled).AsTask()
        );

        // assert
        Assert.Equal(["ProjectCalls.CanWrite"], asked);
        Assert.Equal(["ProjectCalls.CanWrite", nameof(FailToWrite)], listener.Asked.Select(static step => step.Name));
    }

    [Fact]
    public async Task CanHandle_Should_BeAskedOnce_When_TheExecutorAndCodeRunTheSameStep()
    {
        // arrange
        var listener = new Spy();
        var runtime = new StepRuntime(listener);

        // act
        await new StepExecutor(runtime).ExecuteAsync(new CountDown(0), TestContext.Current.CancellationToken);
        await runtime
            .CreateContext(cancellationToken: TestContext.Current.CancellationToken)
            .InvokeAsync(new CountDown(0));

        // assert
        var asked = Assert.Single(listener.Asked);
        Assert.Equal([asked, asked], listener.Selected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_GiveALinkedPlanTheVariablesOfItsCaller_When_TheRuntimeHasAListener(
        bool selects)
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var callee = PlanNode.Ok<CountDown, int>((ref _, scope) => scope.Get(value), parametersRead: [value]);
        var call = PlanNode.Call<CallsOneByHand, CountDown, int>(static (ref _, _) => new(0), callee);
        var plan = new Plan<CallsOneByHand, int>(
            PlanNode.Then(PlanNode.Ok<CallsOneByHand, int>(21), PlanNode.Lambda(value, call)));
        var listener = new Spy(_ => selects);

        // act
        var result = await new StepRuntime(listener).RunAsync(plan, new CallsOneByHand(), default);

        // assert
        Assert.Equal(21, result.Value);
        Assert.Equal(nameof(CountDown), Assert.Single(listener.Asked).Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Record_Should_ReceiveTheStep_When_ExecuteHasNotStarted(bool compiled)
    {
        // arrange
        var recorder = new Recorder();
        var step = new CheckWrite(new Project(1, "Draft"));

        // act
        await RunAsync(new StepRuntime(recorder), CheckWrite.Plan, step, compiled);

        // assert
        Assert.Equal([ProjectCalls.CanWrite(step.Project), "ProjectCalls.CanWrite"], recorder.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_HaveRunTheEarlierSteps_When_CanHandleThrows(bool compiled)
    {
        // arrange
        var log = new CallLog();
        var failing = new Spy(static step =>
            step.Type == typeof(ProjectCalls.Rename) ? throw new TimeoutException("CanHandle") : false
        );

        // act
        var pending = RunAsync(new StepRuntime(log, failing), RenameProject.Plan, new RenameProject(1, "a"), compiled);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => pending.AsTask());

        // assert
        Assert.Equal("CanHandle", error.Message);
        Assert.Equal([ProjectCalls.GetProjectById(1), ProjectCalls.CanWrite(new(1, "Draft"))], log.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Location_Should_PointAtTheCall_When_TheCompositionNumbersIt(bool compiled)
    {
        // arrange
        var listener = Spy.Of<ProjectCalls.GetProjectById>();

        // act
        await RunAsync(new StepRuntime(listener), ReadTwoProjects.Plan, new ReadTwoProjects(1, 2), compiled);

        // assert
        Assert.Equal(
            ["ProjectCalls.GetProjectById(First)", "ProjectCalls.GetProjectById(Second)"],
            listener.Selected.Select(static step => ReadCall(step.Location)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Location_Should_PointAtTheCall_When_ItIsTheOnlyOneWithoutANumber(bool compiled)
    {
        // arrange
        var listener = Spy.Of<WrittenByHand>();

        // act
        await RunAsync(new StepRuntime(listener), CallsOneByHand.Plan, new CallsOneByHand(), compiled);

        // assert
        Assert.Equal("new WrittenByHand(1)", ReadCall(Assert.Single(listener.Selected).Location));
    }

    // The compiled method cannot tell the two calls apart. The walk has the node of each.
    [Fact]
    public async Task Location_Should_PointAtEachCall_When_AWalkMakesTwoCallsWithoutANumber()
    {
        // arrange
        var listener = Spy.Of<WrittenByHand>();

        // act
        await RunAsync(new StepRuntime(listener), CallsTwoByHand.Plan, new CallsTwoByHand(), compiled: false);

        // assert
        Assert.Equal(
            ["new WrittenByHand(1)", "new WrittenByHand(value)"],
            listener.Selected.Select(static step => ReadCall(step.Location)));
    }

    // The location is in no plan that the runtime keeps, so it can only come from the link itself.
    [Fact]
    public async Task Location_Should_PointAtTheLink_When_APlanBuiltByHandCallsItself()
    {
        // arrange
        var location = new SourceLocation("CountDown.cs", 7, 8);
        PlanNode<CountDown, int> body = null!;
        var link =
            PlanNode.CallRecursive<CountDown, CountDown, int>(
                static (ref root, _) => new(root.Value - 1),
                () => body,
                location: location);
        body = PlanNode.Conditional(
            PlanNode.Ok<CountDown, bool>(static (ref root, _) => root.Value > 0),
            link,
            PlanNode.Ok<CountDown, int>(3));
        var listener = new Spy();

        // act
        var result = await new StepRuntime(listener).RunAsync(
            new Plan<CountDown, int>(body),
            new CountDown(2),
            default);

        // assert
        Assert.Equal(3, result.Value);
        Assert.Equal([location, location], listener.Selected.Select(static step => step.Location));
    }

    [Fact]
    public async Task Location_Should_PointAtTheCall_When_TheCompositionIsNotObserved()
    {
        // arrange
        var listener = new Spy();
        var executor = new StepExecutor(new StepRuntime(listener));

        // act
        await executor.ExecuteAsync(new CheckUnobserved(new(1, "Draft")), TestContext.Current.CancellationToken);

        // assert
        var step = Assert.Single(listener.Asked);
        Assert.Equal("ProjectCalls.CanWrite(Project)", ReadCall(step.Location));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ObserveTheCallsWithoutALocation_When_CodeRunsTheCompositionItself()
    {
        // arrange
        var listener = Spy.Of<ProjectCalls.CanWrite>();
        var executor = new StepExecutor(new StepRuntime(listener));

        // act
        var result = await executor.ExecuteAsync(new RunsRename(), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("b", result.Value.Name);
        Assert.Equal(["start ProjectCalls.CanWrite", "end ProjectCalls.CanWrite"], listener.Events);
        Assert.Null(Assert.Single(listener.Selected).Location);
    }

    // The runtime learns the plan of the composition in the second run, and asks about its calls again.
    [Fact]
    public async Task Location_Should_PointAtTheCall_When_CodeRanTheCompositionItselfBefore()
    {
        // arrange
        var listener = new Spy();
        var executor = new StepExecutor(new StepRuntime(listener));
        await executor.ExecuteAsync(new RunsRename(), TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync(new RenameProject(1, "b"), TestContext.Current.CancellationToken);
        var asked = listener.Asked;
        await executor.ExecuteAsync(new RunsRename(), TestContext.Current.CancellationToken);
        await executor.ExecuteAsync(new RenameProject(1, "b"), TestContext.Current.CancellationToken);

        // assert
        string[] calls = ["ProjectCalls.GetProjectById", "ProjectCalls.CanWrite", "ProjectCalls.Rename"];
        Assert.Equal(
            [nameof(RunsRename), .. calls, nameof(RenameProject), .. calls],
            asked.Select(static step => step.Name));
        Assert.Equal(asked, listener.Asked);
        var checks = listener.Selected.Where(static step => step.Type == typeof(ProjectCalls.CanWrite)).ToArray();
        Assert.Null(checks[0].Location);
        Assert.Equal(
            Enumerable.Repeat("ProjectCalls.CanWrite(project)", 3),
            checks[1..].Select(static step => ReadCall(step.Location)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallLog_Should_HoldEveryAttempt_When_AStepIsRetried(bool compiled)
    {
        // arrange
        var log = new CallLog();
        var attempts = new StrongBox<int>();

        // act
        var result = await RunAsync(new StepRuntime(log), RetryFlaky.Plan, new RetryFlaky(attempts), compiled);

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal([new Flaky(attempts), new Flaky(attempts)], log.Calls.Where(static step => step is Flaky));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Replacement_Should_HoldTheStep_When_ItWaitsAndRunsTheOriginal(bool compiled)
    {
        // arrange
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var log = new CallLog();
        var held = ProjectCalls.CanWrite.Replace(
            async (step, context) =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(context.CancellationToken);
                return ProjectCalls.CanWrite.Result.From(await step.RunAsync(context));
            });

        // act
        var pending = RunAsync(new StepRuntime([log], [held]), RenameProject.Plan, new RenameProject(0, "a"), compiled)
            .AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var completedBefore = pending.IsCompleted;
        release.SetResult();
        var result = await pending;

        // assert: the original denies access to project 0, and the log has its call once.
        Assert.False(completedBefore);
        Assert.Equal(new AccessDenied(0), result.Error.Value);
        Assert.Equal([ProjectCalls.GetProjectById(0), ProjectCalls.CanWrite(new(0, "Draft"))], log.Calls);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Replacement_Should_RunTheOriginal_When_ItInvokesItsOwnStep(bool compiled, bool synchronous)
    {
        // arrange
        var calls = 0;
        var log = new CallLog();
        var counted = synchronous
            ? ProjectCalls.CanWrite.Replace(
                (step, context) =>
                {
                    calls++;
                    return new(
                        ProjectCalls.CanWrite.Result.From(context.InvokeAsync(step).AsTask().GetAwaiter().GetResult()));
                })
            : ProjectCalls.CanWrite.Replace(
                async (step, context) =>
                {
                    calls++;
                    await Task.Yield();
                    return ProjectCalls.CanWrite.Result.From(await context.InvokeAsync(step));
                });

        // act
        var result = await RunAsync(
            new StepRuntime([log], [counted]),
            RenameProject.Plan,
            new RenameProject(0, "a"),
            compiled);

        // assert: a listener sees the call of the composition and the call of the function.
        Assert.Equal(1, calls);
        Assert.Equal(new AccessDenied(0), result.Error.Value);
        Assert.Equal(2, log.Calls.Count(static step => step is ProjectCalls.CanWrite));
    }

    // The original calls itself, and each of those calls is replaced again.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Replacement_Should_ReplaceEachLevelOnce_When_ARecursiveStepIsReplaced(bool compiled, bool invokes)
    {
        // arrange
        var values = new List<int>();
        var counted = CountDown.Replace(
            async (step, context) =>
            {
                values.Add(step.Value);
                return CountDown.Result.From(invokes ? await context.InvokeAsync(step) : await step.RunAsync(context));
            });

        // act
        var result = await RunAsync(new StepRuntime(counted), CountDown.Plan, new CountDown(3), compiled);

        // assert
        Assert.Equal(0, result.Value);
        Assert.Equal([2, 1, 0], values);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Replacement_Should_RunOncePerAttempt_When_ItInvokesARetriedStep(bool compiled)
    {
        // arrange
        var calls = 0;
        var attempts = new StrongBox<int>();
        var counted = Flaky.Replace(
            async (step, context) =>
            {
                calls++;
                return Flaky.Result.From(await context.InvokeAsync(step));
            });

        // act
        var result = await RunAsync(new StepRuntime(counted), RetryFlaky.Plan, new RetryFlaky(attempts), compiled);

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal((2, 2), (calls, attempts.Value));
    }

    // Retry invokes the step of a fluent chain without a caller, so it runs itself. In a composition the retried step
    // is a call that the composition makes, so it is replaced again.
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public async Task Replacement_Should_OnlyReplaceACallOfAComposition_When_TheFunctionRetriesItsStep(
        bool inAComposition,
        int expected)
    {
        // arrange
        var calls = 0;
        var attempts = new StrongBox<int>();
        IStep<int> retried = inAComposition
            ? new RetryFlaky(attempts)
            : new Flaky(attempts).Retry(On<TryAgain>(Recurs(3)));
        var nested = Flaky.Replace(
            async (step, context) =>
                Flaky.Result.From(++calls == 1 ? await context.InvokeAsync(retried) : await step.RunAsync(context)));

        // act
        var result = await RunAsync(new StepRuntime(nested), CallsFlaky.Plan, new CallsFlaky(attempts), compiled: true);

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal((expected, 2), (calls, attempts.Value));
    }

    [Fact]
    public async Task Replacement_Should_ApplyToADirectCall_When_TheFunctionInvokesAComposition()
    {
        // arrange
        var projects = new List<int>();
        var counted = ProjectCalls.CanWrite.Replace(
            async (step, context) =>
            {
                projects.Add(step.Project.Id);
                if (step.Project.Id == 1)
                {
                    await context.InvokeAsync(new RenameProject(2, "b"));
                }

                return ProjectCalls.CanWrite.Result.From(Ok());
            });

        // act
        await RunAsync(new StepRuntime(counted), RenameProject.Plan, new RenameProject(1, "a"), compiled: true);

        // assert
        Assert.Equal([1, 2], projects);
    }

    [Fact]
    public async Task Replacement_Should_ApplyToAnInvokedStep_When_TheExecutorRanTheSameStep()
    {
        // arrange
        var runtime = new StepRuntime(CountDown.Replace(static (_, _) => new(5)));
        var executor = new StepExecutor(runtime);
        var context = runtime.CreateContext(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var first = await executor.ExecuteAsync(new CountDown(0), TestContext.Current.CancellationToken);
        var invoked = await context.InvokeAsync(new CountDown(0));
        var second = await executor.ExecuteAsync(new CountDown(0), TestContext.Current.CancellationToken);

        // assert: the step given to the executor runs itself.
        Assert.Equal((0, 5, 0), (first.Value, invoked.Value, second.Value));
    }

    // The table starts with 256 slots and grows. Each call has its own replacement, so a mixed-up entry shows.
    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task CallAsync_Should_KeepTheHandlerOfEachCall_When_TheTableGrows(int runs)
    {
        // arrange
        const int count = 1500;
        var asked = 0;
        var listener = new Spy(_ =>
        {
            asked++;
            return true;
        });
        var replacements = Enumerable
            .Range(1, count)
            .Select(static number => CountDown.Replace(async (step, _) => step.Value + number).In<CountDown>(number));
        var runtime = new StepRuntime([listener], replacements);
        var context = runtime.CreateContext(cancellationToken: TestContext.Current.CancellationToken);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Enumerable
            .Range(0, runs)
            .Select(run => Task.Run(() => RunCallsAsync(run), TestContext.Current.CancellationToken))
            .ToArray();

        // act: each run starts at another call, so that they add different calls at the same time.
        start.SetResult();
        await Task.WhenAll(pending);
        await RunCallsAsync(0);

        // assert
        Assert.Equal(count, asked);

        async Task RunCallsAsync(int run)
        {
            await start.Task;
            for (var i = 0; i < count; i++)
            {
                var number = (i + run * count / runs) % count + 1;
                var result = await context.CallAsync<int, CountDown>(new CountDown(5000), typeof(CountDown), number);
                Assert.Equal(5000 + number, result.Value);
            }
        }
    }

    [Fact]
    public async Task AddFoam_Should_UseTheListenerAndTheReplacement_When_TheContainerHasBoth()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddSingleton(new ConcurrentQueue<string>());
        services.AddFoam().AddDiagnosticEventListener<ContainerListener>();
        services.AddSingleton(
            ProjectCalls.CanWrite.Replace(static (step, _) => new(new AccessDenied(step.Project.Id))));
        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();

        // act
        var result = await scope
            .ServiceProvider.GetRequiredService<IStepExecutor>()
            .ExecuteAsync(new RenameProject(1, "a"), TestContext.Current.CancellationToken);

        // assert
        Assert.True(result is AccessDenied { Id: 1 });
        Assert.Equal(["ProjectCalls.CanWrite"], provider.GetRequiredService<ConcurrentQueue<string>>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExecuteAsync_Should_NotAllocateMore_When_ASynchronousStepIsSelected(bool compiled)
    {
        // arrange
        var plan = compiled ? CheckWrite.Plan : CheckWrite.Plan.RewriteWithoutCompiledMethods();
        var step = new CheckWrite(new Project(1, "Draft"));

        // act
        var expected = Measure(new StepRuntime());
        var actual = Measure(new StepRuntime(new Quiet(typeof(ProjectCalls.CanWrite))));

        // assert
        Assert.Equal(expected, actual);

        long Measure(StepRuntime runtime)
            => Allocations.MeasureSmallestRound(
                () =>
                {
                    var pending = runtime.RunAsync(plan, step, default);
                    return pending.IsCompletedSuccessfully && pending.Result.IsOk;
                },
                iterations: 1024);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExecuteAsync_Should_NotAllocateMore_When_AWaitingStepIsNotSelected(bool selectsAnother)
    {
        // arrange
        var listener = new Quiet(selectsAnother ? typeof(ProjectCalls.CanWrite) : null);

        // act
        var expected = Measure(new StepRuntime());
        var actual = Measure(new StepRuntime(listener));

        // assert
        Assert.Equal(expected, actual);

        static long Measure(StepRuntime runtime)
            => Allocations.MeasureSmallestRound(
                () =>
                {
                    // The continuations run inside SetResult, so all of the run is on this thread.
                    var release = new TaskCompletionSource();
                    var step = new WriteAfterWait(new Project(1, "Draft"), release.Task);
                    var pending = runtime.RunAsync(WriteAfterWait.Plan, step, default);
                    var waits = !pending.IsCompleted;
                    release.SetResult();
                    return waits && pending.IsCompletedSuccessfully && pending.Result.IsOk;
                },
                iterations: 1024);
    }

    internal static readonly AsyncLocal<int> Ambient = new();

    private static ValueTask<Result<T>> RunAsync<TStep, T>(
        StepRuntime runtime,
        Plan<TStep, T> plan,
        TStep step,
        bool compiled)
        where TStep : IStep<T>
    {
        Assert.True(plan.Root.HasCompiledMethod);

        return runtime.RunAsync(
            compiled ? plan : plan.RewriteWithoutCompiledMethods(),
            step,
            runtime.CreateContext(cancellationToken: TestContext.Current.CancellationToken));
    }

    // The source text at a location, up to the end of the call.
    private static string ReadCall(SourceLocation? location, [CallerFilePath] string path = "")
    {
        var (line, column) = (Assert.NotNull(location).Line, location.Value.Column);
        var text = File.ReadLines(path).ElementAt(line - 1)[(column - 1)..];
        return text[..(text.IndexOf(')', StringComparison.Ordinal) + 1)];
    }

    private sealed class ContainerListener(ConcurrentQueue<string> events) : StepListener
    {
        public override bool CanHandle(StepInfo step) => step.Type == typeof(ProjectCalls.CanWrite);

        public override IDisposable Execute(StepInfo step)
        {
            events.Enqueue(step.Name);
            return EmptyScope;
        }
    }

    private sealed class Tracing(Func<StepInfo, bool> select) : StepListener
    {
        public int Started { get; private set; }

        public override bool CanHandle(StepInfo step) => select(step);

        public override IDisposable Execute(StepInfo step)
        {
            Started++;
            return new Activity(step.Name).Start();
        }
    }

    private sealed class Recorder : StepListener, IStepRecorder
    {
        public List<object> Events { get; } = [];

        public override bool CanHandle(StepInfo step) => true;

        public void Record(IStep step) => Events.Add(step);

        public override IDisposable Execute(StepInfo step)
        {
            Events.Add(step.Name);
            return EmptyScope;
        }
    }

    private sealed class Quiet(Type? selected) : StepListener
    {
        public override bool CanHandle(StepInfo step) => step.Type == selected;
    }
}

internal sealed class Spy(Func<StepInfo, bool> select, ConcurrentQueue<string> events, string prefix) : StepListener
{
    private readonly ConcurrentQueue<StepInfo> _asked = new();
    private readonly ConcurrentQueue<StepInfo> _selected = new();

    public Spy() : this(static _ => true) { }

    public Spy(Func<StepInfo, bool> select) : this(select, new(), "") { }

    public StepInfo[] Asked => [.. _asked];

    public StepInfo[] Selected => [.. _selected];

    public string[] Events => [.. events];

    public override bool CanHandle(StepInfo step)
    {
        _asked.Enqueue(step);
        return select(step);
    }

    public override IDisposable Execute(StepInfo step)
    {
        _selected.Enqueue(step);
        events.Enqueue($"{prefix}start {step.Name}");
        return new End(() => events.Enqueue($"{prefix}end {step.Name}"));
    }

    public override void StepError(StepInfo step, Failure failure)
        => events.Enqueue($"{prefix}failed {step.Name} {failure.Type.Name}");

    public static Spy Of<TStep>() => new(static step => step.Type == typeof(TStep));

    private sealed class End(Action end) : IDisposable
    {
        public void Dispose() => end();
    }
}

internal sealed record Project(int Id, string Name);

internal sealed record AccessDenied(int Id);

internal sealed record TryAgain;

internal static partial class ProjectCalls
{
    [Step]
    internal sealed partial record GetProjectById(int Id)
    {
        private async Task<Project> Execute()
        {
            await Task.Yield();
            return new(Id, "Draft");
        }
    }

    [Step]
    internal readonly partial record struct CanWrite(Project Project)
    {
        private Result<Unit> Execute() => Project.Id == 0 ? Error(new AccessDenied(0)) : Ok();
    }

    [Step]
    internal readonly partial record struct Rename(Project Project, string Name)
    {
        private Project Execute() => Project with { Name = Name };
    }
}

[Step]
internal sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in ProjectCalls.GetProjectById(Id)
           where ProjectCalls.CanWrite(project)
           from renamed in ProjectCalls.Rename(project, Name)
           select renamed;
}

[Step]
internal sealed partial record ReadTwoProjects(int First, int Second)
{
    private IStep<string> Execute()
        => from first in ProjectCalls.GetProjectById(First)
           from second in ProjectCalls.GetProjectById(Second)
           select $"{first.Name} {second.Name}";
}

[Step]
internal sealed partial record CheckWrite(Project Project)
{
    private IStep<Unit> Execute() => ProjectCalls.CanWrite(Project);
}

[Step]
internal sealed partial record CheckUnobserved(Project Project) : IUnobservedStep
{
    private IStep<Unit> Execute() => ProjectCalls.CanWrite(Project);
}

[Step]
internal sealed partial record Wait(Task Release)
{
    private async Task<Unit> Execute()
    {
        await Release;
        return default;
    }
}

[Step]
internal sealed partial record WriteAfterWait(Project Project, Task Release)
{
    private IStep<Unit> Execute() => ProjectCalls.CanWrite(Project).Then(_ => new Wait(Release));
}

[Step]
internal sealed partial record FailToWrite(bool Suspends)
{
    private async Task<Unit> Execute()
    {
        if (Suspends)
        {
            await Task.Yield();
        }

        throw new IOException("The disk is full.");
    }
}

[Step]
internal sealed partial record SaveFaulty(bool Suspends)
{
    private IStep<Unit> Execute()
        => ProjectCalls.CanWrite(new Project(1, "Draft")).Then(_ => new FailToWrite(Suspends));
}

[Step]
internal sealed partial record SaveDraftOrThrow(bool Draft)
{
    private IStep<Unit> Execute()
        => Draft ? (IStep<Unit>)ProjectCalls.CanWrite(new Project(1, "Draft")) : new FailToWrite(false);
}

[Step]
internal readonly partial record struct WriteAmbient(int Value)
{
    private Unit Execute()
    {
        StepHandlerTests.Ambient.Value = Value;
        return default;
    }
}

[Step]
internal readonly partial record struct ReadAmbient(List<string> Seen)
{
    private Unit Execute()
    {
        Seen.Add($"{StepHandlerTests.Ambient.Value}, {Activity.Current?.OperationName ?? "no activity"}");
        return default;
    }
}

[Step]
internal sealed partial record WriteRead(List<string> Seen)
{
    private IStep<Unit> Execute() => new WriteAmbient(2).Then(_ => new ReadAmbient(Seen));
}

[Step]
internal sealed partial record WriteWaitRead(List<string> Seen, Task Release)
{
    private IStep<Unit> Execute()
        => from _ in new WriteAmbient(2)
           from __ in new Wait(Release)
           from read in new ReadAmbient(Seen)
           select read;
}

[Step]
internal sealed partial record CountDown(int Value)
{
    private IStep<int> Execute() => Value == 0 ? Ok(0) : new CountDown(Value - 1);
}

[Step]
internal sealed partial record Flaky(StrongBox<int> Attempts)
{
    private Result<int> Execute() => ++Attempts.Value == 1 ? Error(new TryAgain()) : Ok(1);
}

[Step]
internal sealed partial record RetryFlaky(StrongBox<int> Attempts)
{
    private IStep<int> Execute() => new Flaky(Attempts).Retry(On<TryAgain>(Recurs(3)));
}

[Step]
internal sealed partial record CallsFlaky(StrongBox<int> Attempts)
{
    private IStep<int> Execute() => new Flaky(Attempts);
}

internal sealed record WrittenByHand(int Value) : IStep<int>
{
    private static readonly Plan<WrittenByHand, int> s_plan = new(
        PlanNode.LeafAsync<WrittenByHand, int>(static (ref step, _) => new(Ok(step.Value)), CallContract.Empty, []));

    IPlan<int> IStep<int>.Plan => s_plan;
}

[Step]
internal sealed partial record CallsOneByHand
{
    private IStep<int> Execute() => from value in new WrittenByHand(1) select value;
}

[Step]
internal sealed partial record CallsTwoByHand
{
    private IStep<int> Execute()
        => from value in new WrittenByHand(1)
           from next in new WrittenByHand(value)
           select next;
}

// Runs a composition through its own entry and not through the runtime.
internal sealed record RunsRename : IStep<Project>
{
    private static readonly Plan<RunsRename, Project> s_plan = new(
        PlanNode.LeafAsync<RunsRename, Project>(
            static (ref _, context) => new RenameProject(1, "b").RunAsync(context),
            CallContract.Empty,
            []));

    IPlan<Project> IStep<Project>.Plan => s_plan;
}
