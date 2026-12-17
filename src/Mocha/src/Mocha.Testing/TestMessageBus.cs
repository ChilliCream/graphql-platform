using System.Collections.Concurrent;

namespace Mocha.Testing;

/// <summary>
/// Records calls to <see cref="IMessageBus"/> without starting a transport or invoking consumers.
/// Requests require an explicit response or acknowledgement.
/// </summary>
public sealed class TestMessageBus : IMessageBus, IRecordedMessages
{
    private readonly List<RecordedMessage> _messages = [];
    private readonly ConcurrentDictionary<(Type, Type), Delegate> _responders = new();

    /// <summary>
    /// Gets a snapshot of all calls, in recording order, including scheduled messages and requests.
    /// </summary>
    public IReadOnlyList<RecordedMessage> Messages
    {
        get
        {
            lock (_messages)
            {
                return _messages.ToArray();
            }
        }
    }

    /// <summary>Gets the payloads passed to PublishAsync, in recording order.</summary>
    public IReadOnlyList<object> Published => GetMessages(MessageOperation.Publish);

    /// <summary>Gets the payloads passed to SendAsync, in recording order.</summary>
    public IReadOnlyList<object> Sent => GetMessages(MessageOperation.Send);

    /// <summary>Gets the payloads passed to RequestAsync, including unanswered requests.</summary>
    public IReadOnlyList<object> Requested => GetMessages(MessageOperation.Request);

    /// <summary>Gets the payloads passed to ReplyAsync, in recording order.</summary>
    public IReadOnlyList<object> Replied => GetMessages(MessageOperation.Reply);

    /// <summary>
    /// Clears recorded calls and schedules. Configured responses remain in effect.
    /// </summary>
    public void Clear()
    {
        lock (_messages)
        {
            _messages.Clear();
        }
    }

    /// <summary>
    /// Configures a response for the exact request and response types, replacing any prior response.
    /// </summary>
    public TestMessageBus Respond<TRequest, TResponse>(Func<TRequest, TResponse> handler)
        where TRequest : IEventRequest<TResponse>
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RespondAsync<TRequest, TResponse>((request, _) => new(handler(request)));
    }

    /// <summary>
    /// Configures an asynchronous response for the exact request and response types.
    /// </summary>
    public TestMessageBus RespondAsync<TRequest, TResponse>(
        Func<TRequest, CancellationToken, ValueTask<TResponse>> handler)
        where TRequest : IEventRequest<TResponse>
    {
        ArgumentNullException.ThrowIfNull(handler);
        _responders[(typeof(TRequest), typeof(TResponse))] =
            (object message, CancellationToken ct) => handler((TRequest)message, ct);
        return this;
    }

    /// <summary>
    /// Acknowledges requests without a response payload, optionally running a callback first.
    /// </summary>
    public TestMessageBus Acknowledge<TRequest>(
        Func<TRequest, CancellationToken, ValueTask>? handler = null)
        where TRequest : notnull
    {
        _responders[(typeof(TRequest), typeof(void))] =
            (object message, CancellationToken ct) =>
                handler is null ? ValueTask.CompletedTask : handler((TRequest)message, ct);
        return this;
    }

    /// <inheritdoc />
    public ValueTask PublishAsync<T>(T message, CancellationToken cancellationToken = default)
        where T : notnull
        => PublishAsync(message, PublishOptions.Default, cancellationToken);

    /// <inheritdoc />
    public ValueTask PublishAsync<T>(
        T message,
        PublishOptions options,
        CancellationToken cancellationToken = default)
        where T : notnull
    {
        Record(MessageOperation.Publish, message, options, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask SendAsync<T>(T message, CancellationToken cancellationToken = default)
        where T : notnull
        => SendAsync(message, SendOptions.Default, cancellationToken);

    /// <inheritdoc />
    public ValueTask SendAsync<T>(
        T message,
        SendOptions options,
        CancellationToken cancellationToken = default)
        where T : notnull
    {
        Record(MessageOperation.Send, message, options, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask ReplyAsync<TResponse>(
        TResponse response,
        ReplyOptions options,
        CancellationToken cancellationToken = default)
        where TResponse : notnull
    {
        Record(MessageOperation.Reply, response, options, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<TResponse> RequestAsync<TResponse>(
        IEventRequest<TResponse> message,
        CancellationToken cancellationToken = default)
        => RequestAsync(message, SendOptions.Default, cancellationToken);

    /// <inheritdoc />
    public ValueTask<TResponse> RequestAsync<TResponse>(
        IEventRequest<TResponse> message,
        SendOptions options,
        CancellationToken cancellationToken = default)
    {
        Record(MessageOperation.Request, message, options, cancellationToken);
        if (!_responders.TryGetValue((message.GetType(), typeof(TResponse)), out var responder))
        {
            throw ThrowHelper.MissingResponse(message.GetType(), typeof(TResponse));
        }

        var respond = (Func<object, CancellationToken, ValueTask<TResponse>>)responder;
        return RequireResponseAsync(respond(message, cancellationToken));
    }

    private static async ValueTask<T> RequireResponseAsync<T>(ValueTask<T> response)
    {
        var result = await response.ConfigureAwait(false);
        return result is null ? throw ThrowHelper.NullResponse(typeof(T)) : result;
    }

    /// <inheritdoc />
    public ValueTask RequestAsync(object message, CancellationToken cancellationToken = default)
        => RequestAsync(message, SendOptions.Default, cancellationToken);

    /// <inheritdoc />
    public ValueTask RequestAsync(
        object message,
        SendOptions options,
        CancellationToken cancellationToken = default)
    {
        Record(MessageOperation.Request, message, options, cancellationToken);
        if (!_responders.TryGetValue((message.GetType(), typeof(void)), out var responder))
        {
            throw ThrowHelper.MissingAcknowledgement(message.GetType());
        }

        return ((Func<object, CancellationToken, ValueTask>)responder)(message, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<SchedulingResult> SchedulePublishAsync<T>(
        T message,
        DateTimeOffset scheduledTime,
        CancellationToken cancellationToken = default)
        where T : notnull
        => SchedulePublishAsync(message, scheduledTime, PublishOptions.Default, cancellationToken);

    /// <inheritdoc />
    public ValueTask<SchedulingResult> SchedulePublishAsync<T>(
        T message,
        DateTimeOffset scheduledTime,
        PublishOptions options,
        CancellationToken cancellationToken = default)
        where T : notnull
        => Schedule(MessageOperation.SchedulePublish, message, scheduledTime, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask<SchedulingResult> ScheduleSendAsync<T>(
        T message,
        DateTimeOffset scheduledTime,
        CancellationToken cancellationToken = default)
        where T : notnull
        => ScheduleSendAsync(message, scheduledTime, SendOptions.Default, cancellationToken);

    /// <inheritdoc />
    public ValueTask<SchedulingResult> ScheduleSendAsync<T>(
        T message,
        DateTimeOffset scheduledTime,
        SendOptions options,
        CancellationToken cancellationToken = default)
        where T : notnull
        => Schedule(MessageOperation.ScheduleSend, message, scheduledTime, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask<bool> CancelScheduledMessageAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(token);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_messages)
        {
            var index = _messages.FindIndex(m => m.Schedule?.Token == token);
            if (index < 0 || _messages[index].IsCancelled)
            {
                return ValueTask.FromResult(false);
            }

            _messages[index] = _messages[index] with { IsCancelled = true };
            return ValueTask.FromResult(true);
        }
    }

    private ValueTask<SchedulingResult> Schedule(
        MessageOperation operation,
        object message,
        DateTimeOffset scheduledTime,
        object options,
        CancellationToken cancellationToken)
    {
        var schedule = new SchedulingResult
        {
            Token = $"test:{Guid.NewGuid():N}",
            ScheduledTime = scheduledTime,
            IsCancellable = true
        };
        Record(operation, message, options, cancellationToken, schedule);
        return ValueTask.FromResult(schedule);
    }

    private void Record(
        MessageOperation operation,
        object message,
        object options,
        CancellationToken cancellationToken,
        SchedulingResult? schedule = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();

        options = options switch
        {
            PublishOptions { Headers: { } headers } p => p with { Headers = new(headers, headers.Comparer) },
            SendOptions { Headers: { } headers } s => s with { Headers = new(headers, headers.Comparer) },
            ReplyOptions { Headers: { } headers } r => r with { Headers = new(headers, headers.Comparer) },
            _ => options
        };

        lock (_messages)
        {
            _messages.Add(new RecordedMessage(operation, message, options, schedule));
        }
    }

    private object[] GetMessages(MessageOperation kind)
    {
        lock (_messages)
        {
            return _messages.Where(m => m.Kind == kind).Select(m => m.Message).ToArray();
        }
    }
}
