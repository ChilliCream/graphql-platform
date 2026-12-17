using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;
using Mocha.Middlewares;
using Mocha.Sagas;
using Mocha.Transport.InMemory;

namespace Mocha.Testing;

/// <summary>Creates isolated tests of a single saga instance.</summary>
public static class SagaTester
{
    internal static Uri ReplyAddress { get; } = new("queue://test/replies");

    /// <summary>
    /// Creates a tester for a fresh saga definition. The optional clock controls schedule times.
    /// </summary>
    public static SagaTester<TState> Create<TState>(
        Saga<TState> saga,
        TimeProvider? timeProvider = null,
        Action<IServiceCollection>? configureServices = null)
        where TState : SagaStateBase
    {
        ArgumentNullException.ThrowIfNull(saga);
        return new SagaTester<TState>(saga, timeProvider, configureServices);
    }
}

/// <summary>
/// Drives one saga instance through its consumer pipeline with a recording bus.
/// Each expectation checks only the most recent delivery.
/// </summary>
public sealed class SagaTester<TState> : IAsyncDisposable where TState : SagaStateBase
{
    private readonly Saga<TState> _saga;
    private readonly ServiceProvider _services;
    private readonly InMemorySagaStateStorage _storage;
    private readonly Capture _capture = new();
    private readonly List<SagaStepResult<TState>> _history = [];
    private readonly HashSet<RecordedMessage> _released =
        [with(ReferenceEqualityComparer.Instance)];
    private readonly TimeProvider _clock;
    private TState? _state;
    private int _running;

    internal SagaTester(
        Saga<TState> saga,
        TimeProvider? timeProvider,
        Action<IServiceCollection>? configureServices)
    {
        _saga = saga;
        History = _history.AsReadOnly();
        var services = new ServiceCollection();
        configureServices?.Invoke(services);
        if (timeProvider is not null)
        {
            services.AddSingleton(timeProvider);
        }

        _services = services
            .AddInMemorySagas()
            .AddMessageBus()
            .AddInMemory()
            .AddSaga(() => saga)
            .AddDiagnosticEventListener(_capture)
            .Services.AddTestMessageBus()
            .BuildServiceProvider(validateScopes: true);
        _clock = _services.GetService<TimeProvider>() ?? TimeProvider.System;
        _storage = _services.GetRequiredService<InMemorySagaStateStorage>();
        Bus = _services.GetRequiredService<TestMessageBus>();
    }

    /// <summary>Gets the recorded operations across all steps.</summary>
    public TestMessageBus Bus { get; }

    /// <summary>Gets a copy of the active instance or its final state after completion.</summary>
    public TState? State => _state is null ? null : _saga.CopyState(_state);

    /// <summary>Gets all step results in delivery order.</summary>
    public IReadOnlyList<SagaStepResult<TState>> History { get; }

    /// <summary>Gets whether the saga removed its persisted state.</summary>
    public bool IsCompleted { get; private set; }

    private IReadOnlyList<RecordedMessage> LastMessages => _history.LastOrDefault()?.Messages ?? [];

    /// <summary>Creates a sequence of messages and expectations that owns this tester.</summary>
    public SagaTestPlan<TState> Plan() => new(this);

    /// <summary>Seeds the active saga instance before processing the first message.</summary>
    public void SetState(TState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (_history.Count != 0 || _state is not null)
        {
            throw ThrowHelper.SagaAlreadyStarted();
        }

        _ = _services.GetRequiredService<IMessagingRuntime>();
        _state = _saga.CopyState(state);
        _storage.Save(_saga.Name, state.Id, _state);
    }

    internal void SetMetadata(Uri replyAddress, string correlationId)
    {
        if (IsCompleted)
        {
            throw ThrowHelper.SagaCompleted();
        }

        var state = State ?? throw ThrowHelper.NoState();
        state.Metadata.Set(SagaHeaders.ReplyAddress, replyAddress.ToString());
        state.Metadata.Set(SagaHeaders.CorrelationId, correlationId);
        _storage.Save(_saga.Name, state.Id, state);
        _state = state;
    }

    /// <summary>
    /// Delivers an automatically correlated message to the active instance and throws on failure.
    /// </summary>
    public async Task<SagaStepResult<TState>> ExecuteAsync(
        object message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsCompleted)
        {
            throw ThrowHelper.SagaCompleted();
        }

        var runtime = _services.GetRequiredService<IMessagingRuntime>();
        var routes = runtime.Router.GetInboundByConsumer(_saga.Consumer);
        var route = routes.FirstOrDefault(r => r.MessageType?.RuntimeType == message.GetType())
            ?? routes.FirstOrDefault(r => r.MessageType?.RuntimeType.IsInstanceOfType(message) == true)
            ?? throw ThrowHelper.NoSagaRoute(_saga.Name, message.GetType());
        var kind = route.Kind switch
        {
            InboundRouteKind.Request when message is SagaTimedOutEvent => MessageKind.Send,
            InboundRouteKind.Request => MessageKind.Request,
            InboundRouteKind.Send => MessageKind.Send,
            InboundRouteKind.Reply when message is NotAcknowledgedEvent => MessageKind.Fault,
            InboundRouteKind.Reply => MessageKind.Reply,
            _ => MessageKind.Publish
        };

        var input = new MessageInput
        {
            Kind = kind,
            CorrelationId = Guid.NewGuid().ToString("D"),
            ResponseAddress = kind == MessageKind.Request ? SagaTester.ReplyAddress : null,
            Headers = _state is null
                ? null
                : new Dictionary<string, object?> { [SagaHeaders.SagaId] = _state.Id.ToString("D") }
        };
        var result = await DeliverAsync(message, input, cancellationToken).ConfigureAwait(false);
        if (result.Error is { } error)
        {
            ExceptionDispatchInfo.Throw(error);
        }

        if (result.Outcome == SagaOutcome.NotMatched)
        {
            throw ThrowHelper.NoSagaRoute(_saga.Name, message.GetType());
        }

        return result;
    }

    /// <summary>
    /// Delivers a message with the supplied metadata. A missing saga header is never synthesized.
    /// Processing failures are reported on the result. Caller cancellation propagates.
    /// </summary>
    public async Task<SagaStepResult<TState>> DeliverAsync(
        object message,
        MessageInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            throw ThrowHelper.ConcurrentSagaStep();
        }

        try
        {
            var runtime = _services.GetRequiredService<IMessagingRuntime>();
            var scope = _services.CreateAsyncScope();
            await using var lifetime = scope.ConfigureAwait(false);
            var context = SelectContext(runtime, scope.ServiceProvider, message, input, cancellationToken);
            var step = context is null
                ? new SagaStepResult<TState>(null, SagaOutcome.NotMatched, null, null, [], null)
                : await ProcessAsync(context, message).ConfigureAwait(false);
            _history.Add(step);
            return step;
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    /// <summary>Delivers a reply with the endpoint, headers and identifiers of a recorded send.</summary>
    public Task<SagaStepResult<TState>> ReplyToAsync<T>(
        RecordedMessage<T, SendOptions> sent,
        object reply,
        CancellationToken cancellationToken = default)
        => ReplyToAsync(sent.Record, reply, cancellationToken);

    /// <summary>Delivers a reply or negative acknowledgement to a recorded saga send.</summary>
    public Task<SagaStepResult<TState>> ReplyToAsync(
        RecordedMessage sent,
        object reply,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(reply);
        var fault = reply is NotAcknowledgedEvent;
        if (sent.Kind is not (MessageOperation.Send or MessageOperation.ScheduleSend)
            || sent.Options is not SendOptions options
            || (fault ? options.FaultEndpoint : options.ReplyEndpoint) is not { } endpoint
            || !Bus.Messages.Any(m => ReferenceEquals(m, sent)))
        {
            throw ThrowHelper.InvalidSagaSend();
        }

        return DeliverAsync(reply, new MessageInput
        {
            Kind = fault ? MessageKind.Fault : MessageKind.Reply,
            Headers = options.Headers,
            DestinationAddress = endpoint,
            CorrelationId = sent.CorrelationId,
            ConversationId = sent.ConversationId,
            CausationId = sent.MessageId
        }, cancellationToken);
    }

    /// <summary>
    /// Advances the supplied SagaTestClock and drains due operations without invoking consumers.
    /// </summary>
    public IReadOnlyList<RecordedMessage> AdvanceTime(TimeSpan elapsed)
    {
        if (_clock is not SagaTestClock clock)
        {
            throw ThrowHelper.SagaClockRequired();
        }

        clock.Advance(elapsed);
        return TakeDueMessages();
    }

    /// <summary>Returns newly due operations in time order, breaking ties by recording order.</summary>
    public IReadOnlyList<RecordedMessage> TakeDueMessages()
    {
        var now = _clock.GetUtcNow();
        return Bus.Messages
            .Where(m => !m.IsCancelled && m.ScheduledTime <= now && _released.Add(m))
            .OrderBy(m => m.ScheduledTime)
            .ToArray();
    }

    /// <summary>Delivers a released schedule to this saga only.</summary>
    public Task<SagaStepResult<TState>> DeliverAsync(
        RecordedMessage scheduled,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduled);
        if (!_released.Contains(scheduled))
        {
            throw ThrowHelper.InvalidSagaSchedule();
        }

        var input = scheduled.Options switch
        {
            SendOptions send => new MessageInput
            {
                Kind = MessageKind.Send,
                Headers = send.Headers,
                ResponseAddress = send.ReplyEndpoint,
                DestinationAddress = send.Endpoint,
                FaultAddress = send.FaultEndpoint
            },
            PublishOptions publish => new MessageInput
            {
                Kind = MessageKind.Publish,
                Headers = publish.Headers,
                FaultAddress = publish.FaultEndpoint
            },
            _ => throw ThrowHelper.InvalidSagaSchedule()
        };
        return DeliverAsync(scheduled.Message, input with
        {
            MessageId = scheduled.MessageId,
            CorrelationId = scheduled.CorrelationId,
            ConversationId = scheduled.ConversationId
        }, cancellationToken);
    }

    private ReceiveContext? SelectContext(
        IMessagingRuntime runtime,
        IServiceProvider services,
        object message,
        MessageInput input,
        CancellationToken cancellationToken)
    {
        foreach (var route in runtime.Router.GetInboundByConsumer(_saga.Consumer))
        {
            var compatible = input.Kind switch
            {
                MessageKind.Publish => route.Kind == InboundRouteKind.Subscribe,
                MessageKind.Send or MessageKind.Request
                    => route.Kind is InboundRouteKind.Send or InboundRouteKind.Request,
                MessageKind.Reply or MessageKind.Fault => route.Kind == InboundRouteKind.Reply,
                _ => false
            };
            if (!compatible || route.Endpoint is not { } endpoint
                || (input.DestinationAddress is { } address
                    && address != endpoint.Address && address != endpoint.Source.Address))
            {
                continue;
            }

            var context = input.CreateContext(services, endpoint, runtime, message, cancellationToken);
            if (route.Condition.Matches(context))
            {
                return context;
            }
        }

        return null;
    }

    private async Task<SagaStepResult<TState>> ProcessAsync(ReceiveContext context, object message)
    {
        if (_state is not null
            && message is not ICorrelatable { CorrelationId: not null }
            && !Guid.TryParse(context.Headers.GetValue(SagaHeaders.SagaId) as string, out _)
            && _saga.States.Values.Any(s => s.IsInitial && s.Transitions.ContainsKey(message.GetType())))
        {
            throw ThrowHelper.SecondSagaInstance();
        }

        _capture.Reset();
        var start = Bus.Messages.Count;
        Exception? failure = null;
        try
        {
            await _saga.Consumer.ProcessAsync(context).ConfigureAwait(false);
        }
        catch (Exception error) when (!context.CancellationToken.IsCancellationRequested)
        {
            failure = error;
        }

        var result = _capture.Result;
        var outcome = result?.Outcome ?? (failure is null ? SagaOutcome.Ignored : SagaOutcome.Faulted);
        var previous = !IsCompleted && _state?.Id == result?.SagaId ? State : null;
        var current = _capture.State;
        if (current is not null)
        {
            _state = _saga.CopyState(current);
            IsCompleted = outcome == SagaOutcome.Removed;
        }

        return new SagaStepResult<TState>(
            result?.SagaId,
            outcome,
            previous,
            current ?? (previous is null ? null : _saga.CopyState(previous)),
            Array.AsReadOnly(Bus.Messages.Skip(start).ToArray()),
            failure);
    }

    /// <summary>Checks the state name and returns the observed state.</summary>
    public TState ExpectState(string expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return State is { } state && state.State == expected
            ? state
            : throw ThrowHelper.WrongState(expected, State?.State);
    }

    /// <summary>Checks that the saga has completed and its state has been removed.</summary>
    public void ExpectCompleted()
    {
        if (!IsCompleted)
        {
            throw ThrowHelper.SagaNotCompleted(State?.State);
        }
    }

    /// <summary>Returns the single matching message sent in the last step.</summary>
    public TMessage ExpectSentMessage<TMessage>()
        => (TMessage)Single<TMessage>(MessageOperation.Send).Message;

    /// <summary>Returns the single matching message published in the last step.</summary>
    public TMessage ExpectPublishedMessage<TMessage>()
        => (TMessage)Single<TMessage>(MessageOperation.Publish).Message;

    /// <summary>Returns the single matching reply in the last step.</summary>
    public TMessage ExpectReplyMessage<TMessage>()
        => (TMessage)Single<TMessage>(MessageOperation.Reply).Message;

    /// <summary>Returns the options used to send the specified message in the last step.</summary>
    public SendOptions ExpectSendOptions(object message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var isValueType = message.GetType().IsValueType;
        var sent = LastMessages
            .Where(m => m.Kind == MessageOperation.Send
                && (isValueType ? message.Equals(m.Message) : ReferenceEquals(message, m.Message)))
            .ToArray();
        return sent.Length == 1
            ? (SendOptions)sent[0].Options
            : throw ThrowHelper.UnexpectedMessages(MessageOperation.Send, message.GetType(), sent.Length);
    }

    internal RecordedMessage Single<TMessage>(MessageOperation operation)
    {
        var matches = LastMessages
            .Where(m => m.Kind == operation && m.Message is TMessage)
            .ToArray();
        return matches.Length == 1
            ? matches[0]
            : throw ThrowHelper.UnexpectedMessages(operation, typeof(TMessage), matches.Length);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private sealed class Capture : MessagingDiagnosticEventListener
    {
        public SagaExecutionResult? Result { get; private set; }
        public TState? State { get; private set; }

        public void Reset()
        {
            Result = null;
            State = null;
        }

        public override IDisposable Consume(IConsumeContext context) => new Attempt(this, context);

        private sealed class Attempt(Capture capture, IConsumeContext context) : IDisposable
        {
            public void Dispose()
            {
                var feature = context.Features.Get<SagaFeature>();
                capture.Result = feature?.Result;
                capture.State = feature?.CaptureState<TState>();
            }
        }
    }
}
