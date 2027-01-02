using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class TombstoneDispatchTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("publish")]
    [InlineData("send")]
    [InlineData("schedule")]
    public async Task Dispatch_Should_Fail_When_TheDestinationIsAQueueTransport(string operation)
    {
        // arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMessageBus().AddInMemory();
        await using var provider = services.BuildServiceProvider();
        await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>()).StartAsync(TestToken);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var tombstone = new Tombstone<Customer>("a");

        // act
        var error = await Assert.ThrowsAsync<NotSupportedException>(
            async () => await (operation switch
            {
                "publish" => bus.PublishAsync(tombstone, TestToken),
                "send" => bus.SendAsync(tombstone, TestToken),
                _ => bus.PublishAsync(
                    tombstone,
                    new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddDays(1) },
                    TestToken)
            }));

        // assert
        Assert.Equal(
            "The transport 'memory' does not support tombstones. A tombstone goes where "
            + $"'{typeof(Customer).FullName}' goes. Use 'AddMessage' to give "
            + $"'Tombstone<{typeof(Customer).FullName}>' a destination on a transport that supports "
            + "tombstones.",
            error.Message);
    }

    public sealed record Customer;
}
