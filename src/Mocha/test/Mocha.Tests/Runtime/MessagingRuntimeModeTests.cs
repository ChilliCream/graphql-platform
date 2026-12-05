using Microsoft.Extensions.DependencyInjection;
using Mocha.Tests.IntegrationTests;
using Mocha.Transport.InMemory;
using ProcessPayment = Mocha.Tests.IntegrationTests.ProcessPayment;

namespace Mocha.Tests;

public sealed class MessagingRuntimeModeTests
{
    [Fact]
    public async Task Options_Should_ExposeDispatchAndReceive_When_ModeIsNotConfigured()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(MessagingRuntimeMode.DispatchAndReceive, runtime.Options.RuntimeMode);
        Assert.Equal(MessagingRuntimeMode.DispatchAndReceive, runtime.Transports.Single().RuntimeMode);
    }

    [Fact]
    public async Task RuntimeMode_Should_SetRuntimeOptions_When_ConfiguredOnHostBuilder()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder(), MessagingRuntimeMode.DispatchOnly);

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(MessagingRuntimeMode.DispatchOnly, runtime.Options.RuntimeMode);
        Assert.Equal(MessagingRuntimeMode.DispatchOnly, runtime.Transports.Single().RuntimeMode);
    }

    [Fact]
    public async Task RuntimeMode_Should_UseTransportOption_When_TransportSetsMode()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddSingleton(new MessageRecorder());
        services
            .AddMessageBus()
            .AddRequestHandler<ProcessPaymentHandler>()
            .RuntimeMode(MessagingRuntimeMode.DispatchOnly)
            .AddInMemory(t => t.ModifyOptions(o => o.RuntimeMode = MessagingRuntimeMode.DispatchAndReceive));
        await using var provider = services.BuildServiceProvider();
        var runtime = provider.GetMessagingRuntime();

        // act
        await runtime.StartAsync(TestContext.Current.CancellationToken);

        // assert
        var transport = runtime.Transports.Single();
        Assert.Equal(MessagingRuntimeMode.DispatchOnly, runtime.Options.RuntimeMode);
        Assert.Equal(MessagingRuntimeMode.DispatchAndReceive, transport.RuntimeMode);
        Assert.All(transport.ReceiveEndpoints, endpoint => Assert.True(endpoint.IsStarted));
    }

    [Fact]
    public async Task ModifyOptions_Should_SetRuntimeOptions_When_RuntimeModeIsAssigned()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus().AddInMemory().ModifyOptions(o => o.RuntimeMode = MessagingRuntimeMode.DispatchOnly);
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(MessagingRuntimeMode.DispatchOnly, runtime.Options.RuntimeMode);
    }

    [Fact]
    public async Task StartAsync_Should_StartOnlyReplyEndpoints_When_ModeIsDispatchOnly()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder(), MessagingRuntimeMode.DispatchOnly);
        var runtime = provider.GetMessagingRuntime();

        // act
        await runtime.StartAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.True(runtime.IsStarted);
        Assert.Equal(
            [(ReceiveEndpointKind.Default, false), (ReceiveEndpointKind.Reply, true)],
            runtime.Transports.Single().ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task StartAsync_Should_StartAllEndpoints_When_ModeIsDispatchAndReceive()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder(), MessagingRuntimeMode.DispatchAndReceive);
        var runtime = provider.GetMessagingRuntime();

        // act
        await runtime.StartAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [(ReceiveEndpointKind.Default, true), (ReceiveEndpointKind.Reply, true)],
            runtime.Transports.Single().ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task StartAsync_Should_StartAllEndpoints_When_ModeIsNotConfigured()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();

        // act
        await runtime.StartAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [(ReceiveEndpointKind.Default, true), (ReceiveEndpointKind.Reply, true)],
            runtime.Transports.Single().ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task StartAsync_Should_StartOnlyReplyEndpoints_When_TransportIsStartedDispatchOnly()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder(), MessagingRuntimeMode.DispatchOnly);
        var runtime = provider.GetMessagingRuntime();
        var transport = runtime.Transports.Single();

        // act
        await transport.StartAsync(runtime, TestContext.Current.CancellationToken);

        // assert
        Assert.True(transport.IsStarted);
        Assert.Equal(
            [(ReceiveEndpointKind.Default, false), (ReceiveEndpointKind.Reply, true)],
            transport.ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task SendAsync_Should_LeaveMessageInHandlerQueue_When_ModeIsDispatchOnly()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder(), MessagingRuntimeMode.DispatchOnly);
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        var handlerEndpoint = runtime.Transports.Single().ReceiveEndpoints.Single(e => e.Kind == ReceiveEndpointKind.Default);
        var queue = Assert.IsType<InMemoryQueue>(handlerEndpoint.Source);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        // act
        await bus.SendAsync(new ProcessPayment { OrderId = "DISPATCH-ONLY-1", Amount = 1m }, CancellationToken.None);
        await using var queued = queue.ConsumeAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        await queued.MoveNextAsync();

        // assert
        Assert.Equal(runtime.GetMessageType(typeof(ProcessPayment)).Identity, queued.Current.Envelope.MessageType);
        Assert.False(handlerEndpoint.IsStarted);
    }

    [Fact]
    public async Task SendAsync_Should_InvokeHandler_When_ModeIsDispatchAndReceive()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = CreateProvider(recorder, MessagingRuntimeMode.DispatchAndReceive);
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SendAsync(new ProcessPayment { OrderId = "SEND-RECEIVE-1", Amount = 1m }, CancellationToken.None);
        var handled = await recorder.WaitAsync(TimeSpan.FromSeconds(10));

        // assert
        Assert.True(handled);
        var payment = Assert.IsType<ProcessPayment>(Assert.Single(recorder.Messages));
        Assert.Equal("SEND-RECEIVE-1", payment.OrderId);
    }

    [Fact]
    public async Task StopAsync_Should_StopReplyEndpoints_When_ModeIsDispatchOnly()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder(), MessagingRuntimeMode.DispatchOnly);
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(TestContext.Current.CancellationToken);

        // act
        await runtime.StopAsync(TestContext.Current.CancellationToken);

        // assert
        var transport = runtime.Transports.Single();
        Assert.False(runtime.IsStarted);
        Assert.False(transport.IsStarted);
        Assert.Equal(
            [(ReceiveEndpointKind.Default, false), (ReceiveEndpointKind.Reply, false)],
            transport.ReceiveEndpoints.GetEndpointStates());
    }

    private static ServiceProvider CreateProvider(MessageRecorder recorder, MessagingRuntimeMode? mode = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(recorder);
        var builder = services.AddMessageBus().AddRequestHandler<ProcessPaymentHandler>().AddInMemory();

        if (mode is { } runtimeMode)
        {
            builder.RuntimeMode(runtimeMode);
        }

        return services.BuildServiceProvider();
    }
}
