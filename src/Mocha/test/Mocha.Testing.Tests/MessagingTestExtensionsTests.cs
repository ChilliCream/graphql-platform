using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

public sealed class MessagingTestExtensionsTests
{
    [Fact]
    public async Task StartMessageBusAsync_Should_StartOneRuntime_When_ComposingRegistrations()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddMessageBus().AddInMemory();
        services.AddMessageBus().AddRequestHandler<Find, Result>(q => new Result(q.Id));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var bus = Assert.Single(scope.ServiceProvider.GetServices<IMessageBus>());
        var runtime = Assert.Single(provider.GetServices<IMessagingRuntime>());
        Assert.Equal(2, provider.GetServices<IHostedService>().OfType<IMessagingHostedService>().Count());

        // act
        await using (await provider.StartMessageBusAsync(ct))
        {
            var result = await bus.RequestAsync(new Find(12), ct);

            // assert
            Assert.Equal(new Result(12), result);
        }

        Assert.All(runtime.Transports, transport => Assert.False(transport.IsStarted));
    }

    [Fact]
    public async Task AddEventHandler_Should_ObserveOncePerRegistration_When_MultipleDelegates()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<int>();
        await using var provider = new ServiceCollection()
            .AddMessageBus()
            .AddInMemory()
            .AddEventHandler<Changed>(e => events.Add(e.Id))
            .AddEventHandler<Changed>((e, _) =>
            {
                events.Add(e.Id + 1);
                received.SetResult();
                return Task.CompletedTask;
            })
            .Services.BuildServiceProvider(validateScopes: true);
        await using var running = await provider.StartMessageBusAsync(ct);
        await using var scope = provider.CreateAsyncScope();

        // act
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(new Changed(4), ct);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // assert
        Assert.Equal([4, 5], events);
    }

    [Fact]
    public async Task StartMessageBusAsync_Should_RollBackMochaServices_When_StartupFails()
    {
        // arrange
        var calls = new List<string>();
        await using var provider = new ServiceCollection()
            .AddKeyedSingleton("one", new Worker("one", calls))
            .AddMessagingHostedService<Worker>(MessagingWorkers.Runtime, "one")
            .AddSingleton<IHostedService>(_ => throw new NotSupportedException())
            .AddKeyedSingleton("two", new Worker("two", calls))
            .AddMessagingHostedService<Worker>(MessagingWorkers.Outbox, "two")
            .AddKeyedSingleton("three", new Worker("three", calls, fail: true))
            .AddMessagingHostedService<Worker>(MessagingWorkers.Scheduler, "three")
            .BuildServiceProvider();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await provider.StartMessageBusAsync(TestContext.Current.CancellationToken));

        // assert
        Assert.Equal("three", error.Message);
        Assert.Equal(["start one", "start two", "start three", "stop two", "stop one"], calls);
    }

    [Fact]
    public async Task StartMessageBusAsync_Should_RejectOwnership_When_RuntimeBelongsToHost()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = new ServiceCollection()
            .AddMessageBus()
            .AddInMemory()
            .Services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(ct);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await provider.StartMessageBusAsync(ct));

        // assert
        Assert.Contains("already running", error.Message);
        Assert.True(runtime.IsStarted);
    }

    [Fact]
    public async Task StartMessageBusAsync_Should_RejectSecondOwner_When_WorkersOverlap()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var calls = new List<string>();
        await using var provider = new ServiceCollection()
            .AddSingleton(new Worker("outbox", calls))
            .AddMessagingHostedService<Worker>(MessagingWorkers.Outbox)
            .BuildServiceProvider();
        var owner = await provider.StartMessageBusAsync(MessagingWorkers.Outbox, ct);

        // act
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await provider.StartMessageBusAsync(MessagingWorkers.Outbox, ct));
        await owner.DisposeAsync();
        await owner.DisposeAsync();

        // assert
        Assert.Equal(["start outbox", "stop outbox"], calls);
    }

    [Fact]
    public async Task DisposeAsync_Should_DisposeWorkerOnce_When_HostAliasResolved()
    {
        // arrange
        var provider = new ServiceCollection()
            .AddSingleton<DisposableWorker>()
            .AddMessagingHostedService<DisposableWorker>(MessagingWorkers.Outbox)
            .BuildServiceProvider();
        var worker = provider.GetRequiredService<DisposableWorker>();
        var hosted = provider.GetRequiredService<IHostedService>();
        await hosted.StartAsync(TestContext.Current.CancellationToken);
        await hosted.StopAsync(TestContext.Current.CancellationToken);

        // act
        await provider.DisposeAsync();

        // assert
        Assert.Equal(["start", "stop", "dispose"], worker.Calls);
    }

    [Fact]
    public async Task StartMessageBusAsync_Should_ResolveOnlySelectedWorkers_When_Filtered()
    {
        // arrange
        var calls = new List<string>();
        await using var provider = new ServiceCollection()
            .AddSingleton(new Worker("runtime", calls))
            .AddMessagingHostedService<Worker>(MessagingWorkers.Runtime)
            .AddKeyedSingleton<Worker>("outbox", (_, _) => throw new NotSupportedException())
            .AddMessagingHostedService<Worker>(MessagingWorkers.Outbox, "outbox")
            .AddSingleton<IHostedService>(_ => throw new NotSupportedException())
            .BuildServiceProvider();

        // act
        var running = await provider.StartMessageBusAsync(
            MessagingWorkers.Runtime,
            TestContext.Current.CancellationToken);
        await running.DisposeAsync();

        // assert
        Assert.Equal(["start runtime", "stop runtime"], calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeserializeMessage_Should_UseRuntimeSerializer_When_ReadingEnvelope(bool fallback)
    {
        // arrange
        await using var provider = new ServiceCollection()
            .AddMessageBus()
            .AddMessage<Changed>()
            .AddInMemory()
            .Services.BuildServiceProvider();
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var envelope = new MessageEnvelope
        {
            MessageType = fallback ? "urn:unknown" : runtime.GetMessageType(typeof(Changed)).Identity,
            EnclosedMessageTypes = [runtime.GetMessageType(typeof(Changed)).Identity],
            ContentType = MessageContentType.Json.Value,
            Body = """{"Id":17}"""u8.ToArray()
        };

        // act
        var result = runtime.DeserializeMessage(envelope);

        // assert
        Assert.Equal(new Changed(17), result);
    }

    public sealed record Find(int Id) : IEventRequest<Result>;

    public sealed record Result(int Id);

    public sealed record Changed(int Id);

    private sealed class DisposableWorker : IMessagingHostedService, IDisposable
    {
        public List<string> Calls { get; } = [];

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Calls.Add("start");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Calls.Add("stop");
            return Task.CompletedTask;
        }

        public void Dispose() => Calls.Add("dispose");
    }

    private sealed class Worker(string name, List<string> calls, bool fail = false)
        : IMessagingHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            calls.Add($"start {name}");
            return fail ? Task.FromException(new InvalidOperationException(name)) : Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            calls.Add($"stop {name}");
            return Task.CompletedTask;
        }
    }
}
