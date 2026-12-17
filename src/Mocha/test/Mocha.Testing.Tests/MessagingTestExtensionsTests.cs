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
            .AddSingleton<IHostedService>(new Worker("one", calls))
            .AddSingleton<IHostedService>(new UnrelatedWorker())
            .AddSingleton<IHostedService>(new Worker("two", calls))
            .AddSingleton<IHostedService>(new Worker("three", calls, fail: true))
            .BuildServiceProvider();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await provider.StartMessageBusAsync(TestContext.Current.CancellationToken));

        // assert
        Assert.Equal("three", error.Message);
        Assert.Equal(["start one", "start two", "start three", "stop two", "stop one"], calls);
    }

    [Fact]
    public async Task DeserializeMessage_Should_UseRuntimeSerializer_When_ReadingEnvelope()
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
            MessageType = runtime.GetMessageType(typeof(Changed)).Identity,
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

    private sealed class UnrelatedWorker : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StopAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
