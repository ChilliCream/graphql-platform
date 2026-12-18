using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Testing.Tests;

public sealed class TestMessageBusTests
{
    [Fact]
    public async Task Messages_Should_PreserveOperationAndOrder_When_MixingCalls()
    {
        // arrange
        var bus = new TestMessageBus();

        // act
        await bus.PublishAsync("published", TestContext.Current.CancellationToken);
        await bus.SendAsync("sent", TestContext.Current.CancellationToken);
        await bus.ReplyAsync(
            "reply",
            new ReplyOptions { CorrelationId = "abc" },
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [
                (MessageOperation.Publish, "published"),
                (MessageOperation.Send, "sent"),
                (MessageOperation.Reply, "reply")
            ],
            bus.Messages.Select(m => (m.Kind, (string)m.Message)));
        Assert.Equal(
            ["published", "sent", "reply"],
            [
                .. bus.Publications<string>().Select(m => m.Message),
                .. bus.Sends<string>().Select(m => m.Message),
                .. bus.Replies<string>().Select(m => m.Message)
            ]);
        Assert.Equal("abc", Assert.IsType<ReplyOptions>(bus.Messages[2].Options).CorrelationId);
    }

    [Fact]
    public async Task SendAsync_Should_CaptureHeaders_When_CallerMutatesOptions()
    {
        // arrange
        var bus = new TestMessageBus();
        var options = new SendOptions { Headers = new() { ["trace"] = "before" } };

        // act
        await bus.SendAsync("message", options, TestContext.Current.CancellationToken);
        options.Headers["trace"] = "after";

        // assert
        var sent = Assert.IsType<SendOptions>(Assert.Single(bus.Messages).Options);
        Assert.Equal("before", sent.Headers!["trace"]);
    }

    [Fact]
    public async Task Clear_Should_PreserveSnapshotsAndHandlers_When_ReusingBus()
    {
        // arrange
        var bus = new TestMessageBus().Respond<Lookup, int>(q => q.Id);
        await bus.PublishAsync("first", TestContext.Current.CancellationToken);
        var first = bus.Messages;

        // act
        bus.Clear();
        var result = await bus.RequestAsync(new Lookup(14), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("first", Assert.Single(first).Message);
        Assert.Equal(14, result);
        Assert.Equal(new Lookup(14), Assert.Single(bus.Requests<Lookup>()).Message);
        Assert.Empty(bus.Publications<object>());
    }

    [Fact]
    public async Task RequestAsync_Should_PassCancellationAndPropagateFaults_When_ResponderFails()
    {
        // arrange
        var token = TestContext.Current.CancellationToken;
        var bus = new TestMessageBus().RespondAsync<Lookup, int>((_, ct) =>
        {
            Assert.Equal(token, ct);
            return ValueTask.FromException<int>(new TimeoutException());
        });

        // act
        var request = bus.RequestAsync(new Lookup(5), token);

        // assert
        await Assert.ThrowsAsync<TimeoutException>(request.AsTask);
        Assert.Equal(new Lookup(5), Assert.Single(bus.Requests<Lookup>()).Message);
    }

    [Fact]
    public async Task RequestAsync_Should_RequireExplicitResponse_When_OnlyAcknowledgementConfigured()
    {
        // arrange
        var bus = new TestMessageBus().Acknowledge<Lookup>();
        var lookup = new Lookup(3);

        // act
        await bus.RequestAsync((object)lookup, TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await bus.RequestAsync(lookup, TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(
            "No response configured for Lookup. "
            + "Call Respond<Lookup, Int32> before making the request.",
            error.Message);
        Assert.Equal([lookup, lookup], bus.Requests<Lookup>().Select(r => r.Message));
    }

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_CancelExactlyOnce_When_TokenMatches()
    {
        // arrange
        var bus = new TestMessageBus();
        var when = DateTimeOffset.UnixEpoch.AddDays(1);
        var schedule = await bus.ScheduleSendAsync("later", when, TestContext.Current.CancellationToken);
        await bus.SchedulePublishAsync("also later", when, TestContext.Current.CancellationToken);
        var before = bus.Messages;

        // act
        var cancelled = await bus.CancelScheduledMessageAsync(schedule.Token!, TestContext.Current.CancellationToken);
        var repeated = await bus.CancelScheduledMessageAsync(schedule.Token!, TestContext.Current.CancellationToken);

        // assert
        Assert.True(cancelled);
        Assert.False(repeated);
        Assert.False(before[0].IsCancelled);
        Assert.Equal([true, false], bus.Messages.Select(m => m.IsCancelled));
        Assert.Equal([when, when], bus.Messages.Select(m => m.Schedule!.ScheduledTime));
    }

    [Fact]
    public async Task PublishAsync_Should_RecordNothing_When_Cancelled()
    {
        // arrange
        var bus = new TestMessageBus();
        var cancelled = new CancellationToken(true);

        // act
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await bus.PublishAsync("cancelled", cancelled));

        // assert
        Assert.Empty(bus.Messages);
    }

    [Fact]
    public async Task Messages_Should_IncludeEveryCall_When_RecordingConcurrently()
    {
        // arrange
        var bus = new TestMessageBus();
        var numbers = Enumerable.Range(0, 500).ToArray();

        // act
        await Parallel.ForEachAsync(numbers, TestContext.Current.CancellationToken, bus.SendAsync);

        // assert
        Assert.Equal(numbers, bus.Sends<int>().Select(s => s.Message).Order());
    }

    [Fact]
    public async Task AddTestMessageBus_Should_ShareOneRecorderPerProvider_When_ReplacingBus()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus();
        services.AddTestMessageBus();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var other = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();

        // act
        var bus = Assert.Single(scope.ServiceProvider.GetServices<IMessageBus>());
        await bus.PublishAsync("test", TestContext.Current.CancellationToken);

        // assert
        var recorder = provider.GetRequiredService<TestMessageBus>();
        Assert.Same(bus, recorder);
        Assert.Equal("test", Assert.Single(recorder.Publications<string>()).Message);
        Assert.Empty(other.GetRequiredService<TestMessageBus>().Messages);
    }

    private sealed record Lookup(int Id) : IEventRequest<int>;
}
