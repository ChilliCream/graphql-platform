using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Middlewares.Dispatch;

public sealed class DispatchPartitionKeyMiddlewareTests
{
    [Theory]
    [InlineData("order-1")]
    [InlineData("")]
    [InlineData(null)]
    public async Task InvokeAsync_Should_WriteKeyToEnvelope_When_ExtractorReturnsIt(string? key)
    {
        // arrange
        var written = new List<(bool HasKey, object? Key)>();
        var services = new ServiceCollection();
        var builder = services.AddMessageBus();
        builder.AddMessage<KeyedEvent>(m => m.UsePartitionKey<KeyedEvent>(e => e.Key));
        builder.ConfigureMessageBus(b => b.UseDispatch(
            new DispatchMiddlewareConfiguration(
                (_, next) => context =>
                {
                    var hasKey = context.Envelope!.Headers!.TryGetValue(MessageHeaders.PartitionKey.Key, out var value);
                    written.Add((hasKey, value));
                    return next(context);
                },
                "CaptureEnvelope"),
            after: "Serialization"));
        builder.AddInMemory();
        await using var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new KeyedEvent(key), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([(key is not null, key)], written);
    }

    public sealed record KeyedEvent(string? Key);
}
