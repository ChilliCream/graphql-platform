using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;
using Mocha.Middlewares;
using Mocha.Sagas;
using Mocha.Transport.InMemory;

namespace Mocha.Testing;

/// <summary>
/// Creates isolated tests of a single saga instance.
/// </summary>
public static class SagaTester
{
    internal static Uri ReplyAddress { get; } = new("queue://test/replies");

    /// <summary>
    /// Creates a tester for a fresh saga definition. The optional clock controls saga timeouts.
    /// </summary>
    public static SagaTester<TState> Create<TState>(
        Saga<TState> saga,
        TimeProvider? timeProvider = null)
        where TState : SagaStateBase
    {
        ArgumentNullException.ThrowIfNull(saga);
        return new SagaTester<TState>(saga, timeProvider ?? TimeProvider.System);
    }
}

/// <summary>
/// Drives a saga consumer one message at a time with an in-memory store and a recording bus.
/// Each expectation checks only the most recent step.
/// </summary>
public sealed class SagaTester<TState> : IAsyncDisposable where TState : SagaStateBase
{
    private readonly Saga<TState> _saga;
    private readonly ServiceProvider _services;
    private readonly InMemorySagaStateStorage _storage;
    private int _stepStart;

    internal SagaTester(Saga<TState> saga, TimeProvider timeProvider)
    {
        _saga = saga;
        _services = new ServiceCollection()
            .AddSingleton(timeProvider)
            .AddInMemorySagas()
            .AddMessageBus()
            .AddInMemory()
            .AddSaga(() => saga)
            .Services.AddTestMessageBus()
            .BuildServiceProvider(validateScopes: true);
        _storage = _services.GetRequiredService<InMemorySagaStateStorage>();
        Bus = _services.GetRequiredService<TestMessageBus>();
    }

    /// <summary>Gets the recorded operations across all steps.</summary>
    public TestMessageBus Bus { get; }

    /// <summary>Gets the last observed state, including the final state after completion.</summary>
    public TState? State { get; private set; }

    /// <summary>Gets whether the saga has processed a message and removed its persisted state.</summary>
    public bool IsCompleted => State is not null && _storage.Count == 0;

    /// <summary>Creates a sequence of messages and expectations that owns this tester.</summary>
    public SagaTestPlan<TState> Plan() => new(this);

    /// <summary>Seeds the active saga instance before processing the first message.</summary>
    public void SetState(TState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (State is not null)
        {
            throw ThrowHelper.SagaAlreadyStarted();
        }

        _ = _services.GetRequiredService<IMessagingRuntime>();
        _storage.Save(_saga.Name, state.Id, state);
        State = state;
    }

    /// <summary>
    /// Processes a message through the configured consumer pipeline, including saga persistence
    /// and dispatch. Subsequent messages carry the active instance's saga identifier.
    /// </summary>
    public async Task ExecuteAsync(object message, CancellationToken cancellationToken = default)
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

        var context = new ReceiveContext();
        context.Initialize(_services, route.Endpoint!, runtime, cancellationToken);
        context.MessageType = runtime.GetMessageType(message.GetType());
        context.MessageId = Guid.NewGuid().ToString("D");
        context.CorrelationId = Guid.NewGuid().ToString("D");
        context.Features.GetOrSet<MessageParsingFeature>().Message = message;
        var feature = context.Features.GetOrSet<SagaFeature>();

        if (State is { } active)
        {
            context.Headers.Set(SagaContextData.SagaId, active.Id.ToString("D"));
        }

        if (route.Kind == InboundRouteKind.Request)
        {
            context.ResponseAddress = SagaTester.ReplyAddress;
        }

        context.Headers.SetMessageKind(route.Kind switch
        {
            InboundRouteKind.Request => MessageKind.Request,
            InboundRouteKind.Send => MessageKind.Send,
            InboundRouteKind.Reply when message is NotAcknowledgedEvent => MessageKind.Fault,
            InboundRouteKind.Reply => MessageKind.Reply,
            _ => MessageKind.Publish
        });

        _stepStart = Bus.Messages.Count;
        await _saga.Consumer.ProcessAsync(context).ConfigureAwait(false);
        State = feature.State as TState ?? State;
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
        var sent = Bus.Messages.Skip(_stepStart)
            .Where(m => m.Kind == MessageOperation.Send
                && (isValueType ? message.Equals(m.Message) : ReferenceEquals(message, m.Message)))
            .ToArray();
        return sent.Length == 1
            ? (SendOptions)sent[0].Options
            : throw ThrowHelper.UnexpectedMessages(MessageOperation.Send, message.GetType(), sent.Length);
    }

    internal RecordedMessage Single<TMessage>(MessageOperation operation)
    {
        var matches = Bus.Messages.Skip(_stepStart)
            .Where(m => m.Kind == operation && m.Message is TMessage)
            .ToArray();
        return matches.Length == 1
            ? matches[0]
            : throw ThrowHelper.UnexpectedMessages(operation, typeof(TMessage), matches.Length);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _services.DisposeAsync();
}
