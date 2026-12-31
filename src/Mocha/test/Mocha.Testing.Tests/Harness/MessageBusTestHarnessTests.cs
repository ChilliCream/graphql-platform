using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests.Harness;

public sealed class MessageBusTestHarnessTests
{
    private const string AlreadyRunning =
        "The message bus of this host is already running. Call harness.StartAsync once, and only "
        + "for a bare\nservice container. A real host starts the bus itself.";

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_Should_Throw_When_BusIsAlreadyRunning(bool startedByHarness)
    {
        // arrange
        await using var provider = new ServiceCollection()
            .AddMessageBusTestHarness()
            .AddMessageBus()
            .AddInMemory()
            .Services.BuildServiceProvider();
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        if (startedByHarness)
        {
            await harness.StartAsync(CT);
        }
        else
        {
            await runtime.StartAsync(CT);
        }

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.StartAsync(CT));

        // assert
        Assert.Equal(AlreadyRunning, error.Message);
        Assert.True(runtime.IsStarted);
    }

    [Fact]
    public async Task StartAsync_Should_StopStartedWorkersInReverse_When_AWorkerFailsToStart()
    {
        // arrange
        var calls = new List<string>();
        var services = new ServiceCollection().AddMessageBusTestHarness();
        services.AddMessageBus().AddInMemory();
        AddWorker(services, new Worker("one", calls));
        AddWorker(services, new Worker("two", calls) { FailsToStop = true });
        AddWorker(services, new Worker("three", calls) { FailsToStart = true });
        await using var provider = services.BuildServiceProvider();
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.StartAsync(CT));

        // assert
        Assert.Equal("start three failed", error.Message);
        Assert.Equal(["start one", "start two", "start three", "stop two", "stop one"], calls);
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        Assert.False(runtime.IsStarted);
    }

    [Fact]
    public async Task DisposeAsync_Should_StopEveryWorkerAndLogFailures_When_ContainerIsDisposed()
    {
        // arrange
        var calls = new List<string>();
        var logs = new FakeLogCollector();
        var services = new ServiceCollection().AddMessageBusTestHarness();
        services.AddLogging(logging => logging.AddProvider(new FakeLoggerProvider(logs)));
        services.AddMessageBus().AddInMemory();
        services
            .AddKeyedSingleton("disposable", (_, _) => new DisposableWorker("one", calls))
            .AddMessagingHostedService<DisposableWorker>(MessagingWorkers.Outbox, "disposable");
        AddWorker(services, new Worker("two", calls) { FailsToStop = true });
        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<MessageBusTestHarness>().StartAsync(CT);
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();

        // act
        await provider.DisposeAsync();

        // assert
        Assert.Equal(["start one", "start two", "stop two", "stop one", "dispose one"], calls);
        Assert.False(runtime.IsStarted);
        var failure = Assert.Single(logs.GetSnapshot(), l => l.Level >= LogLevel.Error);
        Assert.Equal(
            ("The messaging worker Worker failed to stop.", "stop two failed"),
            (failure.Message, failure.Exception?.Message));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddMessageBusTestHarness_Should_AddOneHarnessToTheBus_When_RegisteredTwice(
        bool beforeTheBus)
    {
        // arrange
        var script = new OrderPlacedScript { Holds = true };
        var services = new ServiceCollection().AddSingleton(script);
        var addHarness = () => services.AddMessageBusTestHarness().AddMessageBusTestHarness();
        var addBus = () => services
            .AddMessageBus()
            .AddEventHandler<OrderPlacedHandler>()
            .AddInMemory();
        if (beforeTheBus)
        {
            addHarness();
            addBus();
        }
        else
        {
            addBus();
            addHarness();
        }

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await provider.GetRequiredService<MessageBusTestHarness>().StartAsync(CT);
        await using var scope = provider.CreateAsyncScope();

        // act
        await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .PublishAsync(new OrderPlaced("o1"), CT);
        await script.EnteredAsync(CT);
        var running = provider.GetRequiredService<HarnessRecorder>().Pending();
        script.Release();

        // assert
        Assert.Single(provider.GetServices<MessageBusTestHarness>());
        Assert.Single(
            provider.GetServices<IMessagingDiagnosticEventListener>().OfType<HarnessListener>());
        Assert.Single(provider.GetServices<IMessagingRuntime>());
        Assert.Contains(PendingWorkKind.Receive, running.Select(p => p.Kind));
    }

    [Fact]
    public void AddMessageBusTestHarness_Should_ConfigureTheSameOptions_When_RegisteredTwice()
    {
        // arrange
        MessageBusTestHarnessOptions? configured = null;

        // act
        using var provider = new ServiceCollection()
            .AddMessageBusTestHarness(options => options.AllowUnreadFailures())
            .AddMessageBusTestHarness(options => configured = options)
            .BuildServiceProvider();

        // assert
        Assert.Same(provider.GetRequiredService<MessageBusTestHarnessOptions>(), configured);
        Assert.True(configured!.UnreadFailuresAllowed);
    }

    [Fact]
    public void AddMessageBusTestHarness_Should_NotBuildTheRuntime_When_HarnessIsResolved()
    {
        // arrange
        var built = false;
        var services = new ServiceCollection().AddMessageBusTestHarness();
        var bus = services.AddMessageBus();
        bus.ConfigureMessageBus(_ => built = true);
        bus.AddInMemory();
        using var provider = services.BuildServiceProvider();

        // act
        provider.GetRequiredService<MessageBusTestHarness>();

        // assert
        Assert.False(built);
    }

    private static void AddWorker(IServiceCollection services, Worker worker)
        => services
            .AddKeyedSingleton(worker.Name, worker)
            .AddMessagingHostedService<Worker>(MessagingWorkers.Outbox, worker.Name);

    private class Worker(string name, List<string> calls) : IMessagingHostedService
    {
        public string Name => name;

        public bool FailsToStart { get; init; }

        public bool FailsToStop { get; init; }

        public Task StartAsync(CancellationToken cancellationToken)
            => Call($"start {name}", FailsToStart);

        public Task StopAsync(CancellationToken cancellationToken)
            => Call($"stop {name}", FailsToStop);

        protected void Record(string call) => calls.Add(call);

        private Task Call(string call, bool fails)
        {
            Record(call);
            return fails
                ? Task.FromException(new InvalidOperationException($"{call} failed"))
                : Task.CompletedTask;
        }
    }

    private sealed class DisposableWorker(string name, List<string> calls)
        : Worker(name, calls), IDisposable
    {
        public void Dispose() => Record($"dispose {Name}");
    }
}
