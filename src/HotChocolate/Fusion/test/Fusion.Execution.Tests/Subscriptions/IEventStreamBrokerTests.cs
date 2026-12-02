using System.Buffers;
using System.Runtime.CompilerServices;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Subscriptions;

public sealed class IEventStreamBrokerTests
{
    [Fact]
    public async Task ReadEventsAsync_Should_ThrowCursorException_When_BrokerRejectsCursorSynchronously()
    {
        // arrange
        IEventStreamBroker broker = new CursorRejectingBroker();

        // act
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            ["topic"],
            "cursor",
            CancellationToken.None);
        await using var enumerator = subscription
            .ReadEventsAsync(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        var exception = await Record.ExceptionAsync(async () => await enumerator.MoveNextAsync());

        // assert
        Assert.IsType<InvalidEventMessageCursorException>(exception);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_NotEnumerate_When_BrokerImplementsOnlySubscribeAsync()
    {
        // arrange
        var broker = new SubscribeOnlyBroker();
        IEventStreamBroker eventStreamBroker = broker;

        // act
        await using var subscription = await eventStreamBroker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            ["topic"],
            cursor: null,
            CancellationToken.None);
        var startedAfterStart = broker.Started;
        bool hasItem;

        await using (var enumerator = subscription
            .ReadEventsAsync(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken))
        {
            hasItem = await enumerator.MoveNextAsync();

            if (hasItem)
            {
                enumerator.Current.Dispose();
            }
        }

        // assert
        Assert.False(startedAfterStart);
        Assert.True(hasItem);
        Assert.True(broker.Started);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_CallSubscribeAsyncOnFirstRead_When_BrokerImplementsOnlySubscribeAsync()
    {
        // arrange
        var broker = new RecordingBroker();
        IEventStreamBroker eventStreamBroker = broker;
        using var cts = new CancellationTokenSource();

        // act
        await using var subscription = await eventStreamBroker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            ["topic"],
            cursor: null,
            cts.Token);
        var callsAfterStart = broker.Calls;
        await using var enumerator = subscription
            .ReadEventsAsync(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await enumerator.MoveNextAsync();

        // assert
        Assert.Equal(0, callsAfterStart);
        Assert.Equal(1, broker.Calls);
        Assert.Equal(cts.Token, broker.ReceivedToken);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_StopReading_When_TokenIsCancelled()
    {
        // arrange
        IEventStreamBroker eventStreamBroker = new SubscribeOnlyBroker();
        using var cts = new CancellationTokenSource();
        await using var subscription = await eventStreamBroker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            ["topic"],
            cursor: null,
            CancellationToken.None);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        var hasItem = await enumerator.MoveNextAsync();
        enumerator.Current.Dispose();
        await cts.CancelAsync();
        var exception = await Record.ExceptionAsync(async () => await enumerator.MoveNextAsync());

        // assert
        Assert.True(hasItem);
        Assert.IsType<OperationCanceledException>(exception, exactMatch: false);
    }

    private sealed class CursorRejectingBroker : IEventStreamBroker
    {
        public IAsyncEnumerable<EventMessage> SubscribeAsync(
            ISubscriptionFieldContext context,
            string[] topics,
            string? cursor,
            CancellationToken cancellationToken)
            => throw new InvalidEventMessageCursorException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingBroker : IEventStreamBroker
    {
        public int Calls { get; private set; }

        public CancellationToken ReceivedToken { get; private set; }

        public IAsyncEnumerable<EventMessage> SubscribeAsync(
            ISubscriptionFieldContext context,
            string[] topics,
            string? cursor,
            CancellationToken cancellationToken)
        {
            Calls++;
            ReceivedToken = cancellationToken;
            return Empty();
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static async IAsyncEnumerable<EventMessage> Empty()
        {
            await Task.Yield();
            yield break;
        }
    }

    private sealed class SubscribeOnlyBroker : IEventStreamBroker
    {
        public bool Started { get; private set; }

        public async IAsyncEnumerable<EventMessage> SubscribeAsync(
            ISubscriptionFieldContext context,
            string[] topics,
            string? cursor,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Started = true;
            await Task.Yield();

            while (true)
            {
                var owner = MemoryPool<byte>.Shared.Rent(2);
                yield return new EventMessage(owner, 0..2, 0..0);
                await Task.Yield();
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class EmptySubscriptionFieldContext : ISubscriptionFieldContext
    {
        public static readonly EmptySubscriptionFieldContext Instance = new();

        private EmptySubscriptionFieldContext()
        {
        }

        public IReadOnlyDictionary<string, IValueNode> Arguments { get; } =
            new Dictionary<string, IValueNode>();

        public bool RequiresCursor => true;
    }
}
