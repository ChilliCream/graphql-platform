using Confluent.Kafka;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaStreamClientTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Close_Should_WaitForTheCallAndTurnLaterCallsAway_When_ACallIsInProgress()
    {
        // arrange
        var client = new KafkaStreamClient(
            new ConsumerBuilder<byte[]?, byte[]>(
                    new ConsumerConfig { BootstrapServers = "localhost:1", GroupId = "closing" })
                .Build());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var call = client.RunAsync(
            consumer =>
            {
                entered.SetResult();
                release.Wait();

                // Throws when the consumer was freed during the call.
                return consumer.Name;
            },
            TestToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // act
        var close = Task.Run(client.Close, TestToken);
        await StreamBus.WaitUntilAsync(() => client.RunAsync(static _ => 0, TestToken).IsFaulted);
        var closedDuringTheCall = await Task.WhenAny(close, Task.Delay(500, TestToken)) == close;
        release.Set();
        var name = await call;
        await close.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // assert
        Assert.False(closedDuringTheCall);
        Assert.NotEmpty(name);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.RunAsync(static _ => 0, TestToken));
    }
}
