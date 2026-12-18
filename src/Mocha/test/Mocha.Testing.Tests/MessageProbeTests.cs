using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

public sealed class MessageProbeTests
{
    [Fact]
    public async Task SubscribeProbe_Should_WakeIndependentWaiters_When_EventArrives()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var builder = new ServiceCollection().AddMessageBus().AddInMemory();
        var probe = builder.SubscribeProbe<Changed>();
        await using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        await using var running = await provider.StartMessageBusAsync(ct);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var first = probe.WaitAsync(e => e.Id == 7, cancellationToken: ct);
        var second = probe.WaitAsync(cancellationToken: ct);

        // act
        await bus.PublishAsync(new Changed(7), ct);

        // assert
        Assert.Equal(new Changed(7), await first);
        Assert.Same(await first, await second);
        Assert.Single(probe.Messages);
    }

    [Fact]
    public async Task WaitAsync_Should_ReadExistingHistory_When_WaitBeginsAfterDelivery()
    {
        // arrange
        var probe = new MessageProbe<int>();
        probe.Record(1);
        var before = probe.Messages;
        probe.Record(2);

        // act
        var result = await probe.WaitAsync(i => i % 2 == 0, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, result);
        Assert.Equal([1], before);
        Assert.Equal([1, 2], probe.Messages);
    }

    [Fact]
    public async Task WaitAsync_Should_LeaveOtherWaitersActive_When_Cancelled()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var probe = new MessageProbe<int>();
        var cancelled = probe.WaitAsync(cancellationToken: cancellation.Token);
        var waiting = probe.WaitAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await cancellation.CancelAsync();
        probe.Record(3);

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(3, await waiting);
    }

    [Fact]
    public async Task WaitAsync_Should_DescribeCheckedMessages_When_TimeoutExpires()
    {
        // arrange
        var probe = new MessageProbe<int>();
        probe.Record(1);

        // act
        var error = await Assert.ThrowsAsync<TimeoutException>(() =>
            probe.WaitAsync(i => i == 2, TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken));

        // assert
        Assert.Equal("No matching Int32 within 00:00:00.0500000. Checked 1 message(s).", error.Message);
    }

    public sealed record Changed(int Id);
}
