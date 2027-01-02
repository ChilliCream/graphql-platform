using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using StackExchange.Redis;
using static HotChocolate.Fusion.Subscriptions.Redis.Properties.RedisResources;

namespace HotChocolate.Fusion.Subscriptions.Redis;

internal sealed class RedisEventStreamBroker(RedisEventStreamOptions options)
    : IEventStreamBroker
{
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly List<RedisSubscription> _subscriptions = [];
    private IConnectionMultiplexer? _multiplexer;
    private bool _ownsMultiplexer;
    private bool _disposed;

    public ValueTask<IEventStreamSubscription> StartSubscriptionAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentOutOfRangeException.ThrowIfZero(topics.Length);

        for (var i = 0; i < topics.Length; i++)
        {
            ArgumentException.ThrowIfNullOrEmpty(topics[i]);
        }

        if (!string.IsNullOrEmpty(cursor))
        {
            throw new InvalidEventMessageCursorException();
        }

        return StartAsync(topics, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        RedisSubscription[] subscriptions;

        lock (_subscriptions)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            subscriptions = [.. _subscriptions];
            _subscriptions.Clear();
        }

        for (var i = 0; i < subscriptions.Length; i++)
        {
            subscriptions[i].Cancel();
        }

        ExceptionDispatchInfo? failure = null;

        for (var i = 0; i < subscriptions.Length; i++)
        {
            try
            {
                await subscriptions[i].DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        if (_ownsMultiplexer && _multiplexer is not null)
        {
            try
            {
                if (_multiplexer is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                else if (_multiplexer is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        failure?.Throw();
    }

    private async ValueTask<IEventStreamSubscription> StartAsync(
        string[] topics,
        CancellationToken cancellationToken)
    {
        var subscription = new RedisSubscription(
            this,
            options.CreateMessageChannel(),
            new SubscriptionSession(),
            topics.Length);

        try
        {
            AddSubscription(subscription);

            using var startCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                subscription.Token);
            var multiplexer = await GetMultiplexerAsync(startCts.Token)
                .ConfigureAwait(false);

            if (!multiplexer.IsConnected)
            {
                throw new RedisConnectionException(
                    ConnectionFailureType.UnableToConnect,
                    RedisEventStreamBroker_NotConnected);
            }

            await subscription
                .SubscribeAsync(
                    multiplexer.GetSubscriber(),
                    topics,
                    TimeSpan.FromMilliseconds(multiplexer.TimeoutMilliseconds),
                    options.OnReceiverReady,
                    startCts.Token)
                .ConfigureAwait(false);

            return subscription;
        }
        catch
        {
            try
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // The start failure is the error to report, not a failure of its teardown.
            }

            throw;
        }
    }

    private void AddSubscription(RedisSubscription subscription)
    {
        lock (_subscriptions)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _subscriptions.Add(subscription);
        }
    }

    private void RemoveSubscription(RedisSubscription subscription)
    {
        lock (_subscriptions)
        {
            _subscriptions.Remove(subscription);
        }
    }

    private async Task<IConnectionMultiplexer> GetMultiplexerAsync(CancellationToken cancellationToken)
    {
        if (options.ConnectionMultiplexer is { } suppliedMultiplexer)
        {
            _multiplexer = suppliedMultiplexer;
            _ownsMultiplexer = false;
            return suppliedMultiplexer;
        }

        if (_multiplexer is { } existingMultiplexer)
        {
            return existingMultiplexer;
        }

        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (_multiplexer is { } connectedMultiplexer)
            {
                return connectedMultiplexer;
            }

            ObjectDisposedException.ThrowIf(_disposed, this);

            var multiplexer = options.ConfigurationOptions is { } configurationOptions
                ? await ConnectionMultiplexer
                    .ConnectAsync(configurationOptions)
                    .ConfigureAwait(false)
                : await ConnectionMultiplexer
                    .ConnectAsync(options.Configuration!)
                    .ConfigureAwait(false);

            if (_disposed)
            {
                await multiplexer.DisposeAsync().ConfigureAwait(false);
                throw new ObjectDisposedException(GetType().FullName);
            }

            _multiplexer = multiplexer;
            _ownsMultiplexer = true;

            return _multiplexer;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private static async Task PumpChannelAsync(
        ChannelMessageQueue queue,
        ChannelWriter<EventMessage> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var channelMessage = await queue.ReadAsync(cancellationToken).ConfigureAwait(false);
                var payload = channelMessage.Message;

                if (payload.IsNull)
                {
                    continue;
                }

                byte[]? body = payload;
                if (body is null)
                {
                    continue;
                }

                var eventMessage = CreateMessage(body);

                if (!await WriteMessageAsync(writer, eventMessage, cancellationToken)
                    .ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ChannelClosedException)
        {
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested
            && ex is ObjectDisposedException or RedisException)
        {
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex);
        }
    }

    private static async ValueTask<bool> WriteMessageAsync(
        ChannelWriter<EventMessage> writer,
        EventMessage eventMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            if (writer.TryWrite(eventMessage))
            {
                return true;
            }

            await writer.WriteAsync(eventMessage, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            eventMessage.Dispose();
            return false;
        }
        catch (ChannelClosedException)
        {
            eventMessage.Dispose();
            return false;
        }
    }

    private static async IAsyncEnumerable<EventMessage> ReadMessagesAsync(
        ChannelReader<EventMessage> reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (true)
        {
            EventMessage? message;
            try
            {
                if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                if (!reader.TryRead(out message))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            yield return message;
        }
    }

    private static async Task WaitForPumpsAsync(Task?[] pumpTasks)
    {
        for (var i = 0; i < pumpTasks.Length; i++)
        {
            if (pumpTasks[i] is not { } pumpTask)
            {
                continue;
            }

            try
            {
                await pumpTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is ObjectDisposedException or RedisException)
            {
            }
        }
    }

    private static async ValueTask UnsubscribeAllAsync(ChannelMessageQueue?[] queues)
    {
        for (var i = 0; i < queues.Length; i++)
        {
            if (queues[i] is not { } queue)
            {
                continue;
            }

            try
            {
                await queue.UnsubscribeAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (RedisException)
            {
            }
        }
    }

    private static RedisChannel CreateRedisChannel(string topic)
        => new(topic, RedisChannel.PatternMode.Literal);

    private static EventMessage CreateMessage(ReadOnlySpan<byte> body)
    {
        var owner = MemoryPool<byte>.Shared.Rent(body.Length);
        body.CopyTo(owner.Memory.Span);

        return new EventMessage(owner, 0..body.Length, 0..0);
    }

    private static void DisposeQueuedMessages(Channel<EventMessage> channel)
    {
        while (channel.Reader.TryRead(out var message))
        {
            message.Dispose();
        }
    }

    private sealed class RedisSubscription(
        RedisEventStreamBroker broker,
        Channel<EventMessage> channel,
        SubscriptionSession session,
        int topicCount) : IEventStreamSubscription
    {
        private readonly ChannelMessageQueue?[] _queues = new ChannelMessageQueue?[topicCount];
        private readonly Task?[] _pumpTasks = new Task?[topicCount];
        private int _disposed;

        public CancellationToken Token => session.Token;

        public void Cancel() => session.Cancel();

        public async Task SubscribeAsync(
            ISubscriber subscriber,
            string[] topics,
            TimeSpan timeout,
            Action? onReceiverReady,
            CancellationToken startToken)
        {
            for (var i = 0; i < topics.Length; i++)
            {
                startToken.ThrowIfCancellationRequested();

                var subscribe = subscriber.SubscribeAsync(CreateRedisChannel(topics[i]));

                try
                {
                    _queues[i] = await subscribe
                        .WaitAsync(timeout, startToken)
                        .ConfigureAwait(false);
                }
                catch
                {
                    UnsubscribeWhenCompleted(subscribe);
                    throw;
                }

                onReceiverReady?.Invoke();
                _pumpTasks[i] = PumpChannelAsync(_queues[i]!, channel.Writer, session.Token);
            }
        }

        public async IAsyncEnumerable<EventMessage> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed == 1, this);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                session.Token);

            await foreach (var message in ReadMessagesAsync(channel.Reader, linked.Token)
                .ConfigureAwait(false))
            {
                yield return message;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            try
            {
                session.Cancel();
                await WaitForPumpsAsync(_pumpTasks).ConfigureAwait(false);
                await UnsubscribeAllAsync(_queues).ConfigureAwait(false);
            }
            finally
            {
                broker.RemoveSubscription(this);
                channel.Writer.TryComplete();
                DisposeQueuedMessages(channel);
                session.Dispose();
            }
        }

        private static void UnsubscribeWhenCompleted(Task<ChannelMessageQueue> subscribe)
        {
            _ = subscribe.ContinueWith(
                static async completed =>
                {
                    if (!completed.IsCompletedSuccessfully)
                    {
                        _ = completed.Exception;
                        return;
                    }

                    try
                    {
                        await completed.Result.UnsubscribeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (
                        ex is ObjectDisposedException
                            or RedisException
                            or TimeoutException
                            or OperationCanceledException)
                    {
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private sealed class SubscriptionSession : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();

        public CancellationToken Token => _cts.Token;

        public void Cancel()
        {
            if (!_cts.IsCancellationRequested)
            {
                _cts.Cancel();
            }
        }

        public void Dispose()
        {
            _cts.Dispose();
        }
    }
}
