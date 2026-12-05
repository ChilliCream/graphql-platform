using Microsoft.Extensions.DependencyInjection;
using Mocha.Tests.IntegrationTests;
using Mocha.Transport.InMemory;
using ProcessPayment = Mocha.Tests.IntegrationTests.ProcessPayment;

namespace Mocha.Tests;

public sealed class MessagingRuntimeModeTests
{
    [Fact]
    public async Task StartAsync_Should_StartOnlyReplyEndpoints_When_ModeIsSendOnly()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();

        // act
        await runtime.StartAsync(MessagingRuntimeMode.SendOnly, TestContext.Current.CancellationToken);

        // assert
        var transport = runtime.Transports.Single();
        Assert.Equal(MessagingRuntimeMode.SendOnly, runtime.Mode);
        Assert.Equal(MessagingRuntimeMode.SendOnly, transport.RuntimeMode);
        Assert.True(runtime.IsStarted);
        Assert.Equal(
            [(ReceiveEndpointKind.Default, false), (ReceiveEndpointKind.Reply, true)],
            transport.ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task StartAsync_Should_StartAllEndpoints_When_ModeIsSendAndReceive()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();

        // act
        await runtime.StartAsync(MessagingRuntimeMode.SendAndReceive, TestContext.Current.CancellationToken);

        // assert
        var transport = runtime.Transports.Single();
        Assert.Equal(MessagingRuntimeMode.SendAndReceive, runtime.Mode);
        Assert.Equal(MessagingRuntimeMode.SendAndReceive, transport.RuntimeMode);
        Assert.Equal(
            [(ReceiveEndpointKind.Default, true), (ReceiveEndpointKind.Reply, true)],
            transport.ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task StartAsync_Should_StartAllEndpoints_When_NoModeIsGiven()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();

        // act
        await runtime.StartAsync(TestContext.Current.CancellationToken);

        // assert
        var transport = runtime.Transports.Single();
        Assert.Equal(MessagingRuntimeMode.SendAndReceive, runtime.Mode);
        Assert.Equal(MessagingRuntimeMode.SendAndReceive, transport.RuntimeMode);
        Assert.Equal(
            [(ReceiveEndpointKind.Default, true), (ReceiveEndpointKind.Reply, true)],
            transport.ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task StartAsync_Should_StartOnlyReplyEndpoints_When_TransportIsStartedSendOnly()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();
        var transport = runtime.Transports.Single();

        // act
        await transport.StartAsync(runtime, MessagingRuntimeMode.SendOnly, TestContext.Current.CancellationToken);

        // assert
        Assert.True(transport.IsStarted);
        Assert.Equal(MessagingRuntimeMode.SendOnly, transport.RuntimeMode);
        Assert.Equal(
            [(ReceiveEndpointKind.Default, false), (ReceiveEndpointKind.Reply, true)],
            transport.ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task SendAsync_Should_LeaveMessageInHandlerQueue_When_ModeIsSendOnly()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(MessagingRuntimeMode.SendOnly, TestContext.Current.CancellationToken);
        var handlerEndpoint = runtime.Transports.Single().ReceiveEndpoints.Single(e => e.Kind == ReceiveEndpointKind.Default);
        var queue = Assert.IsType<InMemoryQueue>(handlerEndpoint.Source);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        // act
        await bus.SendAsync(new ProcessPayment { OrderId = "SEND-ONLY-1", Amount = 1m }, CancellationToken.None);
        await using var queued = queue.ConsumeAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        await queued.MoveNextAsync();

        // assert
        Assert.Equal(runtime.GetMessageType(typeof(ProcessPayment)).Identity, queued.Current.Envelope.MessageType);
        Assert.False(handlerEndpoint.IsStarted);
    }

    [Fact]
    public async Task SendAsync_Should_InvokeHandler_When_ModeIsSendAndReceive()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = CreateProvider(recorder);
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(MessagingRuntimeMode.SendAndReceive, TestContext.Current.CancellationToken);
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
    public async Task StartAsync_Should_Throw_When_RuntimeIsStartedInDifferentMode()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(MessagingRuntimeMode.SendOnly, TestContext.Current.CancellationToken);

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await runtime.StartAsync(
                MessagingRuntimeMode.SendAndReceive,
                TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(
            "Messaging runtime is already started in mode 'SendOnly' and cannot be started in mode 'SendAndReceive'",
            exception.Message);
        Assert.Equal(MessagingRuntimeMode.SendOnly, runtime.Mode);
    }

    [Fact]
    public async Task StartAsync_Should_NotChangeEndpoints_When_RuntimeIsStartedInSameMode()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(MessagingRuntimeMode.SendOnly, TestContext.Current.CancellationToken);

        // act
        await runtime.StartAsync(MessagingRuntimeMode.SendOnly, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [(ReceiveEndpointKind.Default, false), (ReceiveEndpointKind.Reply, true)],
            runtime.Transports.Single().ReceiveEndpoints.GetEndpointStates());
    }

    [Fact]
    public async Task StopAsync_Should_StopReplyEndpoints_When_ModeIsSendOnly()
    {
        // arrange
        await using var provider = CreateProvider(new MessageRecorder());
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(MessagingRuntimeMode.SendOnly, TestContext.Current.CancellationToken);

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

    private static ServiceProvider CreateProvider(MessageRecorder recorder)
    {
        var services = new ServiceCollection();
        services.AddSingleton(recorder);
        services.AddMessageBus().AddRequestHandler<ProcessPaymentHandler>().AddInMemory();

        return services.BuildServiceProvider();
    }
}
