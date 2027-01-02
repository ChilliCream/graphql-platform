using System.Threading.Tasks.Sources;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class PlanContractTests
{
    [Fact]
    public async Task ExecuteAsync_Should_UseTheFluentPlanAndTheChildPlan()
    {
        IStep<int> step = new PlannedNumber(41).Map(static number => number + 1);
        Assert.NotSame(((IStep<int>)new HandWrittenNumber(42)).Plan, step.Plan);

        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_MapADeclaredFailureThroughTheFluentPlan()
    {
        IStep<int> step = ((Result<int>)Error("source")).MapError(static _ => new Rejected());

        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.IsType<Rejected>(result.Error.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RunResultAsAStep()
    {
        IStep<int> step = Ok(42);
        Assert.IsType<Plan<Result<int>, int>>(step.Plan);

        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(42, result.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_UseTheSelectedUsingPlan(bool explicitRelease)
    {
        using var resource = new TrackedResource();
        var releases = 0;
        IStep<int> step = explicitRelease
            ? Using(
                Ok(resource),
                static _ => new PlannedNumber(42),
                item =>
                {
                    Assert.Same(resource, item);
                    releases++;
                    return Ok();
                })
            : Using(Ok(resource), static _ => new PlannedNumber(42));
        IStep<int> other = explicitRelease
            ? Using(Ok(resource), static _ => Ok(0))
            : Using(Ok(resource), static _ => Ok(0), static _ => Ok());
        Assert.NotSame(step.Plan, other.Plan);

        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(42, result.Value);
        Assert.Equal(explicitRelease ? 1 : 0, releases);
        Assert.Equal(explicitRelease ? 0 : 1, resource.Disposals);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RunGeneratedLeafAndCompositionAndHandWrittenStep()
    {
        IStep<int> leaf = new PlanContractNumber(41);
        IStep<int> composition = new PlanContractComposed();
        IStep<int> handWritten = new HandWrittenNumber(42);
        Assert.Same(handWritten.Plan, ((IStep<int>)new HandWrittenNumber(0)).Plan);

        Assert.Equal(
            41,
            (await TestExecutor.ExecuteAsync(leaf, cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(
            42,
            (
                await TestExecutor.ExecuteAsync(
                    composition,
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(
            42,
            (
                await TestExecutor.ExecuteAsync(
                    handWritten,
                    cancellationToken: TestContext.Current.CancellationToken)).Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_PreserveTheScopedRuntimeForInvokedChildren()
    {
        var services = new ServiceCollection();
        services.AddFoam();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
        var runtime = scope.ServiceProvider.GetRequiredService<StepRuntime>();

        var result = await executor.ExecuteAsync(
            new InvokeChild(new RuntimeProbe()),
            TestContext.Current.CancellationToken);

        Assert.NotSame(StepRuntime.Default, runtime);
        Assert.Same(runtime, result.Value);
    }

    [Fact]
    public void Rewrite_Should_DropTheStepEntryMark_When_ThePlanIsRunByTheStepEntry()
    {
        // arrange
        var plan = PlanContractComposed.Plan;

        // act
        var rewritten = plan.RewriteWithoutCompiledMethods();

        // assert
        Assert.True(plan.IsRunByStepEntry);
        Assert.False(rewritten.IsRunByStepEntry);
    }

    [Fact]
    public async Task InvokeAsync_Should_UseTheDefaultRuntimeWhenTheContextHasNoRuntime()
    {
        StepContext context = default;

        var result = await context.InvokeAsync(new RuntimeProbe());

        Assert.Same(StepRuntime.Default, result.Value);
    }

    [Theory]
    [InlineData("async-step", "default")]
    [InlineData("async-step", "bound-default")]
    [InlineData("async-step", "same")]
    [InlineData("async-step", "other")]
    [InlineData("async-plan", "default")]
    [InlineData("async-plan", "bound-default")]
    [InlineData("async-plan", "same")]
    [InlineData("async-plan", "other")]
    [InlineData("async-run", "default")]
    [InlineData("async-run", "bound-default")]
    [InlineData("async-run", "same")]
    [InlineData("async-run", "other")]
    public async Task DirectRuntimeEntry_Should_UseTheReceiverForNestedChildren(string entry, string binding)
    {
        var runtime = new StepRuntime();
        var other = new StepRuntime();
        var step = new InvokeChild(new RuntimeProbe());
        using var source = new CancellationTokenSource();
        StepContext context = default;
        if (binding == "bound-default")
        {
            context = StepRuntime.Default.CreateContext(cancellationToken: source.Token);
        }
        else if (binding is "same" or "other")
        {
            var executor = new StepExecutor(binding == "same" ? runtime : other);
            await executor.ExecuteAsync(new ContextProbe(value => context = value), source.Token);
        }

        Assert.Same(runtime, (await runtime.ExecuteAsync(new RuntimeProbe(), context)).Value);

        var result = entry switch
        {
            "async-step" => await runtime.ExecuteAsync(step, context),
            "async-plan" => await runtime.ExecuteAsync(InvokeChildAsyncPlan, step, context),
            "async-run" => await runtime.RunAsync(InvokeChildAsyncPlan, step, context),
            _ => throw new ArgumentException(entry)
        };

        Assert.Same(runtime, result.Value);
        Assert.Same(
            binding == "same" ? runtime
                : binding == "other" ? other : StepRuntime.Default,
            (await context.InvokeAsync(new RuntimeProbe())).Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InterfacePlanEntry_Should_UseTheExplicitRuntime(bool typedPlan, bool differentlyBound)
    {
        var runtime = new StepRuntime();
        var other = new StepRuntime();
        var step = new InvokeChild(new RuntimeProbe());
        StepContext context = default;
        if (differentlyBound)
        {
            await new StepExecutor(other).ExecuteAsync(
                new ContextProbe(value => context = value),
                TestContext.Current.CancellationToken);
        }

        IPlan<StepRuntime> plan = typedPlan ? InvokeChildAsyncPlan : ((IStep<StepRuntime>)step).Plan;
        var result = await plan.ExecuteAsync(runtime, step, context);

        Assert.Same(
            differentlyBound ? other : StepRuntime.Default,
            (await context.InvokeAsync(new RuntimeProbe())).Value);
        Assert.Same(runtime, (await runtime.ExecuteAsync(step, context)).Value);
        var actual =
            ReferenceEquals(result.Value, runtime) ? "explicit"
            : ReferenceEquals(result.Value, other) ? "incoming context"
            : ReferenceEquals(result.Value, StepRuntime.Default) ? "default" : "unexpected";
        Assert.Equal("explicit", actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterfacePlanEntry_Should_NotStartAPrecanceledLeaf(bool typedPlan)
    {
        var starts = 0;
        using var source = new CancellationTokenSource();
        source.Cancel();
        IStep<int> step = typedPlan
            ? new PlannedNumber(42, () => starts++)
            : new CancellationProbe<int>(_ => Ok(++starts));
        IPlan<int> plan = step.Plan;
        var runtime = new StepRuntime();
        var context = StepRuntime.Default.CreateContext(cancellationToken: source.Token);

        var error = await Record.ExceptionAsync(async () => { _ = await plan.ExecuteAsync(runtime, step, context); });

        Assert.Equal(0, starts);
        Assert.Equal(
            source.Token,
            Assert.IsType<OperationCanceledException>(error, exactMatch: false).CancellationToken);
    }

    [Fact]
    public async Task InterfacePlanEntry_Should_NotEnterAPrecanceledHandWrittenParentEvenWhenItsChildChecks()
    {
        var parentStarts = 0;
        var childStarts = 0;
        IStep<Unit> child = new ContextProbe(_ => childStarts++);
        IStep<Unit> parent = new AsyncContextProbe(context =>
        {
            parentStarts++;
            return context.InvokeAsync(child);
        });
        IPlan<Unit> plan = parent.Plan;
        using var source = new CancellationTokenSource();
        source.Cancel();
        var context = StepRuntime.Default.CreateContext(cancellationToken: source.Token);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await plan.ExecuteAsync(new StepRuntime(), parent, context)
        );

        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(0, childStarts);
        Assert.Equal(0, parentStarts);
    }

    [Fact]
    public async Task DirectRuntimeEntry_Should_PreserveScopeAndCancellationWhenRebinding()
    {
        var services = new ServiceCollection();
        services.AddFoam();
        services.AddScoped<ScopeMarker>();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
        var outerRuntime = scope.ServiceProvider.GetRequiredService<StepRuntime>();
        var runtime = new StepRuntime();
        var marker = new ScopeMarker();
        using var request = new CancellationTokenSource();
        using var supplied = new CancellationTokenSource();
        var alreadyCancelled = new CancellationToken(canceled: true);
        var runtimes = new List<StepRuntime>();
        var bodyChild = new InvokeChild(
            new RuntimeProbe(context =>
            {
                Assert.Same(scope.ServiceProvider, context.Services);
                Assert.Same(scope.ServiceProvider.GetRequiredService<ScopeMarker>(), context.Get<ScopeMarker>());
                Assert.Same(marker, context.GetScoped<ScopeMarker>());
                Assert.Equal(supplied.Token, context.CancellationToken);
                Assert.Equal(supplied.Token, context.GetScoped<CancellationToken>());
            }));
        var body = new AsyncContextProbe(async context =>
        {
            var result = await runtime.ExecuteAsync(InvokeChildAsyncPlan, bodyChild, context);
            runtimes.Add(result.Value);
            return Ok();
        });
        var cleanupChild = new InvokeChild(
            new RuntimeProbe(context =>
            {
                Assert.Same(scope.ServiceProvider, context.Services);
                Assert.Same(marker, context.GetScoped<ScopeMarker>());
                Assert.Equal(CancellationToken.None, context.CancellationToken);
                Assert.Equal(CancellationToken.None, context.GetScoped<CancellationToken>());
            }));
        var cleanup = new AsyncContextProbe(async context =>
        {
            Assert.Equal(CancellationToken.None, context.CancellationToken);
            var result = await runtime.ExecuteAsync(Provide(cleanupChild, alreadyCancelled), context);
            runtimes.Add(result.Value);
            runtimes.Add((await context.InvokeAsync(new RuntimeProbe())).Value);
            return Ok();
        });
        var work = Provide(Provide(body.Finally(cleanup), supplied.Token), marker);

        Assert.True((await executor.ExecuteAsync(work, request.Token)).IsOk);
        Assert.Equal([runtime, runtime, outerRuntime], runtimes);
    }

    [Fact]
    public async Task ExecuteAsync_Should_PreserveTheTypedFailure()
    {
        var error = new Rejected();
        var step = new TypedFailure(Error(error));

        TypedOutcome result = await new StepExecutor().ExecuteAsync(step, TestContext.Current.CancellationToken);

        Assert.False(result.Untyped.IsOk);
        Assert.Equal(typeof(Rejected), result.Untyped.Error.Type);
        Assert.Same(error, result.Untyped.Error.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotStartTheLeafWhenAlreadyCancelled()
    {
        var starts = 0;
        var leaf = new PlannedNumber(42, () => starts++);
        var token = new CancellationToken(canceled: true);

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await TestExecutor.ExecuteAsync(leaf, cancellationToken: token)
        );

        Assert.Equal(token, exception.CancellationToken);
        Assert.Equal(0, starts);
    }

    [Fact]
    public async Task ExecuteAsync_Should_UseThePlanOfASynchronousStepAndOfChildrenCreatedByTheWalk()
    {
        var step = new PlannedNumber(42);
        var plan = new Plan<PlannedNumber, int>(
            PlanNode.CallAsync<PlannedNumber, PlannedNumber, int>(static (ref root, _) => root));
        var erasedPlan = new Plan<PlannedNumber, int>(
            PlanNode.CallAsync<PlannedNumber, IStep<int>, int>(static (ref root, _) => root));

        Assert.Equal(42, (await StepRuntime.Default.ExecuteAsync<int>(step, default)).Value);
        Assert.Equal(42, (await StepRuntime.Default.ExecuteAsync(plan, step, default)).Value);
        Assert.Equal(42, (await StepRuntime.Default.ExecuteAsync(erasedPlan, step, default)).Value);
    }

    [Fact]
    public async Task RunAsync_Should_NotStartAChildCompositionWhenItsFactoryCancels()
    {
        using var cancellation = new CancellationTokenSource();
        var cleanups = 0;
        var plan =
            PlanNode.CallAsync<int, IStep<int>, int>(
                (ref _, _) =>
                {
                    cancellation.Cancel();
                    return Ok(42).Finally(new PlannedNumber(0, () => cleanups++).Map(static _ => default(Unit)));
                });

        var pending = PlanNode
            .RunAsync(plan, 0, StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token))
            .AsTask();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(0, cleanups);
    }

    [Fact]
    public async Task ExecuteAsync_Should_CheckCancellationBeforeRunningAKnownPlan()
    {
        var starts = 0;
        var step = new PlannedNumber(42, () => starts++);
        var context = StepRuntime.Default.CreateContext(cancellationToken: new CancellationToken(canceled: true));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StepRuntime.Default.ExecuteAsync(PlannedNumber.Plan, step, context).AsTask()
        );
        Assert.Equal(0, starts);
    }

    // The figure is that of an optimized build.
#if !DEBUG
    [Fact]
    public void ExecuteAsync_Should_NotAllocateForAPrebuiltInlineAsyncLeaf()
    {
        IStep<int> step = new InlineAsyncNumber(42);
        var executor = new StepExecutor();
        var token = TestContext.Current.CancellationToken;
        Assert.False(InlineAsyncNumber.Plan.Root.IsSynchronous);
        Assert.False(InlineAsyncNumber.Plan.Root.HasCompiledMethod);

        var allocated = Allocations.MeasureSmallestRound(
            () =>
            {
                var pending = executor.ExecuteAsync(step, token);
                return pending.IsCompletedSuccessfully && pending.Result.Value == 42;
            },
            iterations: 4096);

        Assert.Equal(0, allocated);
    }
#endif

    [Fact]
    public async Task RunAsync_Should_IsolateAPendingAsyncLeafAndConsumeItOnce()
    {
        var source = new PendingResult();
        var ambient = new AsyncLocal<int> { Value = 7 };
        var starts = 0;
        var step = new InlineAsyncNumber(41);
        var plan = new Plan<InlineAsyncNumber, int>(
            PlanNode.LeafAsync<InlineAsyncNumber, int>(
                (ref root, _) =>
                {
                    starts++;
                    Assert.Equal(7, ambient.Value);
                    ambient.Value = 99;
                    return source.WaitFor(++root.Number);
                },
                CallContract.Empty,
                []));

        var pending = StepRuntime.Default.RunAsync(plan, ref step, default).AsTask();

        Assert.False(pending.IsCompleted);
        Assert.Equal(7, ambient.Value);
        Assert.Equal(41, step.Number);
        source.Complete();
        var result = await pending.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(42, result.Value);
        Assert.Equal(1, starts);
        Assert.Equal(1, source.Consumptions);
    }

    [Fact]
    public async Task RunAsync_Should_PreferTheCompiledMethodToTheAsyncLeaf()
    {
        var plan = new Plan<InlineAsyncNumber, int>(
            InlineAsyncNumber.Plan.Root.WithCompiledAsync(static (ref step, _) => new(Ok(++step.Number))));
        var step = new InlineAsyncNumber(41);

        var result = await StepRuntime.Default.RunAsync(plan, ref step, default);

        Assert.Equal(42, result.Value);
        Assert.Equal(41, step.Number);
    }

    [Fact]
    public async Task RunAsync_Should_NotStartAnAsyncLeafWhenAlreadyCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var starts = 0;
        var plan = new Plan<InlineAsyncNumber, int>(
            PlanNode.LeafAsync<InlineAsyncNumber, int>((ref _, _) => new(Ok(++starts)), CallContract.Empty, []));

        var pending = StepRuntime
            .Default.RunAsync(
                plan,
                new InlineAsyncNumber(0),
                StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token))
            .AsTask();

        Assert.True(pending.IsCanceled);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(0, starts);
    }

    [Fact]
    public async Task ExecuteAsync_Should_WaitForSuspendedDisposal()
    {
        var resource = new SuspendedDisposal();
        var step = Using(Ok(resource), static _ => Ok(42));

        var pending = new StepExecutor().ExecuteAsync(step, TestContext.Current.CancellationToken).AsTask();

        Assert.False(pending.IsCompleted);
        Assert.Equal(1, resource.Disposals);
        resource.Complete();
        Assert.Equal(42, (await pending.WaitAsync(TestContext.Current.CancellationToken)).Value);
        Assert.Equal(1, resource.Disposals);
    }

    [Fact]
    public async Task RunAsync_Should_CaptureAnInlineAsyncLeafFault()
    {
        var fault = new InvalidOperationException("leaf fault");
        var plan = new Plan<InlineAsyncNumber, int>(
            PlanNode.LeafAsync<InlineAsyncNumber, int>((ref _, _) => throw fault, CallContract.Empty, []));

        var pending = StepRuntime.Default.ExecuteAsync(plan, new InlineAsyncNumber(0), default).AsTask();

        Assert.True(pending.IsFaulted);
        Assert.Same(fault, await Assert.ThrowsAsync<InvalidOperationException>(() => pending));
    }

    private struct InlineAsyncNumber(int number) : IStep<int>
    {
        public static Plan<InlineAsyncNumber, int> Plan { get; } =
            new(
                PlanNode.LeafAsync<InlineAsyncNumber, int>(
                    static (ref step, _) => new(Ok(step.Number)),
                    CallContract.Empty,
                    []));

        public int Number = number;

        IPlan<int> IStep<int>.Plan => Plan;
    }

    private sealed class PendingResult : IValueTaskSource<Result<int>>
    {
        private ManualResetValueTaskSourceCore<Result<int>> _source;
        private int _value;

        public int Consumptions { get; private set; }

        public ValueTask<Result<int>> WaitFor(int value)
        {
            _value = value;
            return new(this, _source.Version);
        }

        public void Complete() => _source.SetResult(Ok(_value));

        public Result<int> GetResult(short token)
        {
            Consumptions++;
            return _source.GetResult(token);
        }

        public ValueTaskSourceStatus GetStatus(short token) => _source.GetStatus(token);

        public void OnCompleted(
            Action<object?> continuation,
            object? state,
            short token,
            ValueTaskSourceOnCompletedFlags flags)
            => _source.OnCompleted(continuation, state, token, flags);
    }

    private sealed record HandWrittenNumber(int Number) : IStep<int>
    {
        private static readonly Plan<HandWrittenNumber, int> s_plan = new(
            PlanNode.LeafAsync<HandWrittenNumber, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => new(Ok(Number));
    }

    private sealed record PlannedNumber(int Number, Action? OnStart = null) : IStep<int>
    {
        public static Plan<PlannedNumber, int> Plan { get; } =
            new(
                PlanNode.LeafAsync<PlannedNumber, int>(
                    static (ref step, _) => new(step.Read()),
                    CallContract.Empty,
                    [],
                    isSynchronous: true));

        IPlan<int> IStep<int>.Plan => Plan;

        public ValueTask<Result<int>> RunAsync(StepContext context) => throw new NotSupportedException();

        private Result<int> Read()
        {
            OnStart?.Invoke();
            return Ok(Number);
        }
    }

    private sealed class SuspendedDisposal : IAsyncDisposable
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Disposals { get; private set; }

        public void Complete() => _completion.SetResult();

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return new(_completion.Task);
        }
    }

    private sealed class TrackedResource : IDisposable
    {
        public int Disposals { get; private set; }

        public void Dispose() => Disposals++;
    }

    private sealed class RuntimeProbe(Action<StepContext>? observe = null) : IStep<StepRuntime>, IPlan<StepRuntime>
    {
        public IPlan<StepRuntime> Plan => this;

        public ValueTask<Result<StepRuntime>> ExecuteAsync(
            StepRuntime runtime,
            IStep<StepRuntime> step,
            StepContext context)
        {
            observe?.Invoke(context);
            return new(Ok(runtime));
        }
    }

    private sealed record InvokeChild(IStep<StepRuntime> Child) : IStep<StepRuntime>
    {
        private static readonly Plan<InvokeChild, StepRuntime> s_plan = new(
            PlanNode.LeafAsync<InvokeChild, StepRuntime>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<StepRuntime> IStep<StepRuntime>.Plan => s_plan;

        private ValueTask<Result<StepRuntime>> Execute(StepContext context) => context.InvokeAsync(Child);
    }

    private static Plan<InvokeChild, StepRuntime> InvokeChildAsyncPlan { get; } =
        new(PlanNode.CallAsync<InvokeChild, IStep<StepRuntime>, StepRuntime>(static (ref root, _) => root.Child));

    private sealed record ContextProbe(Action<StepContext> Observe) : IStep<Unit>
    {
        private static readonly Plan<ContextProbe, Unit> s_plan = new(
            PlanNode.LeafAsync<ContextProbe, Unit>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        private ValueTask<Result<Unit>> Execute(StepContext context)
        {
            Observe(context);
            return new(Ok());
        }
    }

    private sealed record AsyncContextProbe(Func<StepContext, ValueTask<Result<Unit>>> Invoke) : IStep<Unit>
    {
        private static readonly Plan<AsyncContextProbe, Unit> s_plan = new(
            PlanNode.LeafAsync<AsyncContextProbe, Unit>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        private ValueTask<Result<Unit>> Execute(StepContext context) => Invoke(context);
    }

    private sealed class ScopeMarker;

    private sealed record Rejected;

    private sealed record TypedFailure(Failure Failure) : ITypedStep<int, TypedOutcome>
    {
        private static readonly Plan<TypedFailure, int> s_plan = new(
            PlanNode.Fail<TypedFailure, int>(static (ref step, _) => step.Failure));

        IPlan<int> IStep<int>.Plan => s_plan;
    }

    private readonly record struct TypedOutcome(Result<int> Untyped) : IStepResult<TypedOutcome, int>
    {
        public bool IsOk => Untyped.IsOk;

        public static TypedOutcome From(Result<int> result) => new(result);
    }
}

[Step]
internal sealed partial record PlanContractNumber(int Number)
{
    private int Execute() => Number;
}

[Step]
internal sealed partial record PlanContractComposed
{
    private IStep<int> Execute() => new PlanContractNumber(41).Map(static number => number + 1);
}
