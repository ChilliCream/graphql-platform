using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;
namespace Foam;

public sealed class StepExecutorTests
{
    [Fact]
    public async Task ExecuteAsync_Should_UseServicesFromTheCurrentScope()
    {
        var services = new ServiceCollection();
        services.AddScoped<ScopedService>();
        Assert.Same(services, services.AddFoam().Services);
        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var firstExecutor = first.ServiceProvider.GetRequiredService<IStepExecutor>();
        var secondExecutor = second.ServiceProvider.GetRequiredService<IStepExecutor>();
        var step = new ReadScopedService();

        var token = TestContext.Current.CancellationToken;
        var firstResult = await firstExecutor.ExecuteAsync(step, token);
        var secondResult = await secondExecutor.ExecuteAsync(step, token);

        Assert.Same(first.ServiceProvider.GetRequiredService<ScopedService>(), firstResult.Value);
        Assert.Same(second.ServiceProvider.GetRequiredService<ScopedService>(), secondResult.Value);
        Assert.NotSame(firstResult.Value, secondResult.Value);
        Assert.Same(firstExecutor, first.ServiceProvider.GetRequiredService<IStepExecutor>());
        Assert.NotSame(firstExecutor, secondExecutor);
        var runtime = first.ServiceProvider.GetRequiredService<StepRuntime>();
        Assert.Same(runtime, second.ServiceProvider.GetRequiredService<StepRuntime>());
        Assert.NotSame(StepRuntime.Default, runtime);
    }

    [Fact]
    public void AddFoam_Should_RegisterEachServiceOnlyOnce()
    {
        var services = new ServiceCollection();
        services.AddFoam();
        services.AddFoam();

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(StepRuntime));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IStepExecutor));
    }

    [Fact]
    public void AddFoam_Should_NotAllowResolvingTheExecutorFromTheRootProvider()
    {
        using var provider = new ServiceCollection().AddFoam().Services.BuildServiceProvider(validateScopes: true);

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IStepExecutor>());
    }

    [Fact]
    public async Task AddDiagnosticEventListener_Should_ObserveTheStepRun_When_TheListenerHasADependency()
    {
        // arrange
        var calls = new ConcurrentQueue<string>();
        var services = new ServiceCollection();
        services.AddSingleton(calls);
        services.AddFoam().AddDiagnosticEventListener<FirstListener>();
        await using var provider = BuildValidatedProvider(services);

        // act
        await ChargeInAScopeAsync(provider);

        // assert
        Assert.Equal(["first start", "first end"], calls);
    }

    [Fact]
    public async Task AddDiagnosticEventListener_Should_ObserveOnce_When_TheTypeIsRegisteredTwice()
    {
        // arrange
        var calls = new ConcurrentQueue<string>();
        var services = new ServiceCollection();
        services.AddSingleton(calls);
        services.AddFoam().AddDiagnosticEventListener<FirstListener>().AddDiagnosticEventListener<FirstListener>();
        await using var provider = BuildValidatedProvider(services);

        // act
        await ChargeInAScopeAsync(provider);

        // assert
        Assert.Equal(["first start", "first end"], calls);
    }

    [Fact]
    public async Task AddDiagnosticEventListener_Should_NestInRegistrationOrder_When_TwoTypesAreRegistered()
    {
        // arrange
        var calls = new ConcurrentQueue<string>();
        var services = new ServiceCollection();
        services.AddSingleton(calls);
        services.AddFoam().AddDiagnosticEventListener<SecondListener>().AddDiagnosticEventListener<FirstListener>();
        await using var provider = BuildValidatedProvider(services);

        // act
        await ChargeInAScopeAsync(provider);

        // assert
        Assert.Equal(["second start", "first start", "first end", "second end"], calls);
    }

    [Fact]
    public async Task AddDiagnosticEventListener_Should_KeepTheListener_When_AddFoamIsCalledAgain()
    {
        // arrange
        var calls = new ConcurrentQueue<string>();
        var services = new ServiceCollection();
        services.AddSingleton(calls);
        services.AddFoam().AddDiagnosticEventListener<FirstListener>();
        services.AddFoam();
        await using var provider = BuildValidatedProvider(services);

        // act
        await ChargeInAScopeAsync(provider);

        // assert
        Assert.Equal(["first start", "first end"], calls);
    }

    [Fact]
    public async Task AddDiagnosticEventListener_Should_ObserveTheStepRun_When_AnInstanceIsRegistered()
    {
        // arrange
        var calls = new ConcurrentQueue<string>();
        var services = new ServiceCollection();
        services.AddFoam().AddDiagnosticEventListener(new FirstListener(calls));
        await using var provider = BuildValidatedProvider(services);

        // act
        await ChargeInAScopeAsync(provider);

        // assert
        Assert.Equal(["first start", "first end"], calls);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task AddDiagnosticEventListener_Should_DependOnTheOrder_When_AnInstanceAndItsTypeAreRegistered(
        bool instanceFirst,
        int observations)
    {
        // arrange
        var calls = new ConcurrentQueue<string>();
        var services = new ServiceCollection();
        services.AddSingleton(calls);
        var builder = services.AddFoam();
        if (instanceFirst)
        {
            builder.AddDiagnosticEventListener(new FirstListener(calls)).AddDiagnosticEventListener<FirstListener>();
        }
        else
        {
            builder.AddDiagnosticEventListener<FirstListener>().AddDiagnosticEventListener(new FirstListener(calls));
        }
        await using var provider = BuildValidatedProvider(services);

        // act
        await ChargeInAScopeAsync(provider);

        // assert
        Assert.Equal(observations, calls.Count(entry => entry == "first start"));
    }

    [Fact]
    public void AddDiagnosticEventListener_Should_FailTheBuild_When_TheListenerNeedsAScopedService()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddScoped<ScopedService>();
        services.AddFoam().AddDiagnosticEventListener<ScopedDependencyListener>();

        // act
        var exception = Assert.Throws<AggregateException>(() => BuildValidatedProvider(services));

        // assert
        Assert.Contains(
            exception.InnerExceptions,
            inner => inner.ToString().Contains("Cannot consume scoped service", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AddDiagnosticEventListener_Should_DisposeTheListener_When_TheContainerCreatedIt()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddFoam().AddDiagnosticEventListener<DisposableListener>();
        var provider = BuildValidatedProvider(services);
        await ChargeInAScopeAsync(provider);
        var listener = Assert.IsType<DisposableListener>(provider.GetRequiredService<StepListener>());
        Assert.False(listener.Disposed);

        // act
        await provider.DisposeAsync();

        // assert
        Assert.True(listener.Disposed);
    }

    [Fact]
    public async Task AddDiagnosticEventListener_Should_NotDisposeTheListener_When_AnInstanceIsRegistered()
    {
        // arrange
        var listener = new DisposableListener();
        var services = new ServiceCollection();
        services.AddFoam().AddDiagnosticEventListener(listener);
        var provider = BuildValidatedProvider(services);
        await ChargeInAScopeAsync(provider);

        // act
        await provider.DisposeAsync();

        // assert
        Assert.False(listener.Disposed);
    }

    [Fact]
    public void AddDiagnosticEventListener_Should_Throw_When_AnArgumentIsNull()
    {
        var builder = new ServiceCollection().AddFoam();

        Assert.Throws<ArgumentNullException>(
            "builder",
            () => default(IFoamBuilder)!.AddDiagnosticEventListener<DisposableListener>());
        Assert.Throws<ArgumentNullException>(
            "builder",
            () => default(IFoamBuilder)!.AddDiagnosticEventListener(new DisposableListener()));
        Assert.Throws<ArgumentNullException>("listener", () => builder.AddDiagnosticEventListener(null!));
    }

    [Fact]
    public async Task ExecuteAsync_Should_WorkWithoutAContainer()
    {
        var result = await new StepExecutor().ExecuteAsync(Ok(42), CancellationToken.None);

        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RejectNullSteps()
    {
        IStepExecutor executor = new StepExecutor();

        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ArgumentNullException>(
            "step",
            async () => await executor.ExecuteAsync<int>(null!, token));
        await Assert.ThrowsAsync<ArgumentNullException>(
            "step",
            async () => await executor.ExecuteAsync<int, TypedResult>(null!, token));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ThrowBeforeStartingTheStep_When_AlreadyCancelled()
    {
        var step = new ReadCancellationToken();
        var token = new CancellationToken(canceled: true);
        IStepExecutor executor = new StepExecutor();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await executor.ExecuteAsync(step, token)
        );

        Assert.Equal(token, exception.CancellationToken);
        Assert.False(step.WasStarted);
    }

    [Fact]
    public async Task ExecuteAsync_Should_PassTheCancellationTokenToTheStep()
    {
        using var source = new CancellationTokenSource();
        var step = new ReadCancellationToken();

        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: source.Token);

        Assert.Equal(source.Token, result.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_InferTheTypedResult_When_GivenATypedStep()
    {
        IStepExecutor executor = new StepExecutor();
        var step = new TypedStep();

        var token = TestContext.Current.CancellationToken;
        TypedResult typed = await executor.ExecuteAsync(step, token);
        Result<string> mapped = await executor.ExecuteAsync(step.Map(value => $"Value: {value}"), token);

        Assert.Equal(42, typed.Number);
        Assert.Equal("Value: 42", mapped.Value);
    }

    private static ServiceProvider BuildValidatedProvider(IServiceCollection services)
        => services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

    private static async Task ChargeInAScopeAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
        await executor.ExecuteAsync(new Tests.StepListeners.ChargeObserved(1), TestContext.Current.CancellationToken);
    }

    private abstract class ChargeListener(string name, ConcurrentQueue<string> calls) : StepListener
    {
        public override bool CanHandle(StepInfo step) => step.Type == typeof(Tests.StepListeners.ChargeObserved);

        public override IDisposable Execute(StepInfo step)
        {
            calls.Enqueue(name + " start");
            return new Scope(name, calls);
        }

        private sealed class Scope(string name, ConcurrentQueue<string> calls) : IDisposable
        {
            public void Dispose() => calls.Enqueue(name + " end");
        }
    }

    private sealed class FirstListener(ConcurrentQueue<string> calls) : ChargeListener("first", calls);

    private sealed class SecondListener(ConcurrentQueue<string> calls) : ChargeListener("second", calls);

    private sealed class ScopedDependencyListener(ScopedService service) : StepListener
    {
        public ScopedService Service { get; } = service;

        public override bool CanHandle(StepInfo step) => false;
    }

    private sealed class DisposableListener : StepListener, IDisposable
    {
        public bool Disposed { get; private set; }

        public override bool CanHandle(StepInfo step) => false;

        public void Dispose() => Disposed = true;
    }

    private sealed class ScopedService;

    private sealed class ReadScopedService : IStep<ScopedService>
    {
        private static readonly Plan<ReadScopedService, ScopedService> s_plan = new(
            PlanNode.LeafAsync<ReadScopedService, ScopedService>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<ScopedService> IStep<ScopedService>.Plan => s_plan;

        private ValueTask<Result<ScopedService>> Execute(StepContext context) => new(Ok(context.Get<ScopedService>()));
    }

    private sealed class ReadCancellationToken : IStep<CancellationToken>
    {
        private static readonly Plan<ReadCancellationToken, CancellationToken> s_plan = new(
            PlanNode.LeafAsync<ReadCancellationToken, CancellationToken>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<CancellationToken> IStep<CancellationToken>.Plan => s_plan;

        public bool WasStarted { get; private set; }

        private ValueTask<Result<CancellationToken>> Execute(StepContext context)
        {
            WasStarted = true;
            return new(Ok(context.CancellationToken));
        }
    }

    private sealed class TypedStep : ITypedStep<int, TypedResult>
    {
        private static readonly Plan<TypedStep, int> s_plan = new(
            PlanNode.LeafAsync<TypedStep, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            await Task.Yield();
            return Ok(42);
        }
    }

    private readonly record struct TypedResult(int Number) : IStepResult<TypedResult, int>
    {
        public bool IsOk => true;

        public static TypedResult From(Result<int> result) => new(result.Value);
    }
}
