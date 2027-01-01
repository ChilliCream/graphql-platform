using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Events;
using Mocha.Features;
using Mocha.Utils;

namespace Mocha.Sagas;

/// <summary>
/// Base class for all sagas, orchestrating long-running business processes as a state machine
/// driven by incoming messages.
/// </summary>
/// <remarks>
/// A saga correlates multiple messages across time, maintaining persistent state and transitioning
/// through defined states in response to events. Derive from <see cref="Saga{TState}"/> to define
/// concrete state types and transition logic.
/// </remarks>
public abstract partial class Saga : IFeatureProvider
{
    /// <summary>
    /// Creates a new saga instance and initializes its internal consumer.
    /// </summary>
    protected Saga()
    {
        Consumer = new SagaConsumer(this);
    }

    /// <summary>
    /// Gets the consumer that receives and dispatches messages to this saga.
    /// </summary>
    public Consumer Consumer { get; }

    /// <summary>
    /// Gets the feature collection associated with this saga, used to attach cross-cutting capabilities.
    /// </summary>
    public IFeatureCollection Features { get; } = new FeatureCollection();

    /// <summary>
    /// Gets the serializer used to persist and restore saga state.
    /// </summary>
    public ISagaStateSerializer StateSerializer { get; protected internal set; } = null!;

    /// <summary>
    /// Returns a detached copy of the state using this saga's configured serializer.
    /// </summary>
    public TState CopyState<TState>(TState state) where TState : SagaStateBase
    {
        ArgumentNullException.ThrowIfNull(state);
        var serializer = StateSerializer ?? throw ThrowHelper.SagaNotInitialized();
        using var writer = new PooledArrayWriter();
        serializer.Serialize(state, writer);
        return serializer.Deserialize<TState>(writer.WrittenMemory)
            ?? throw ThrowHelper.InvalidSagaSnapshot(typeof(TState));
    }

    // Reads the copy back as the state type of the saga, which is how a store reads a state.
    internal virtual SagaStateBase CopyStateAsStored(SagaStateBase state) => CopyState(state);

    // Cancels the timeout of a new instance, unless the stored instance holds its token.
    internal virtual ValueTask CancelUncommittedTimeoutAsync(
        IServiceProvider services,
        string token,
        Guid sagaId) => default;

    /// <summary>
    /// Gets the logical name of this saga, used for logging, diagnostics, and state store identification.
    /// </summary>
    public string Name { get; protected set; } = "__Unnamed";

    /// <summary>
    /// Gets the stable URN identity of this saga.
    /// </summary>
    public string Urn { get; private protected set; } = null!;

    /// <summary>
    /// Gets the dispatch endpoint used to send response messages when the saga completes a request-reply flow.
    /// </summary>
    public IDispatchEndpoint ResponseEndpoint { get; protected set; } = null!;

    /// <summary>
    /// Gets the CLR type of the state object managed by this saga.
    /// </summary>
    public abstract Type StateType { get; }

    /// <summary>
    /// Gets the dictionary of all configured states in this saga, keyed by state name.
    /// </summary>
    public abstract IReadOnlyDictionary<string, SagaState> States { get; }

    /// <summary>
    /// Gets the compiled saga configuration containing the resolved state machine definition.
    /// </summary>
    protected internal SagaConfiguration Configuration { get; private protected set; } = null!;

    /// <summary>
    /// Processes an incoming message by loading or creating saga state, executing transitions, and persisting the result.
    /// </summary>
    /// <param name="context">The consume context providing the incoming message, headers, and runtime services.</param>
    /// <returns>
    /// <see langword="true"/> if the event was handled by this saga;
    /// <see langword="false"/> if no saga instance exists for the correlation identifier and the event is ignored.
    /// </returns>
    /// <exception cref="SagaInstanceNotFoundException">
    /// Thrown when no saga instance exists for an event correlated through <see cref="ICorrelatable"/> and the saga
    /// faults on a missing instance.
    /// </exception>
    public abstract Task<bool> HandleEvent(IConsumeContext context);

    /// <summary>
    /// Returns a description of the saga's state machine, including its states, transitions, and events.
    /// </summary>
    /// <remarks>
    /// This is used for visualization, diagnostics, and tooling support to introspect the saga topology at runtime.
    /// </remarks>
    /// <returns>A <see cref="SagaDescription"/> containing the full state machine definition.</returns>
    public SagaDescription Describe()
    {
        var states = new List<SagaStateDescription>();

        foreach (var (stateName, state) in States)
        {
            var transitions = new List<SagaTransitionDescription>();

            foreach (var (eventType, transition) in state.Transitions)
            {
                transitions.Add(
                    new SagaTransitionDescription(
                        transition.Urn,
                        DescriptionHelpers.GetTypeName(eventType),
                        eventType.FullName,
                        transition.TransitionTo,
                        transition.TransitionKind,
                        transition.Publish.IsEmpty
                            ? null
                            : transition
                                .Publish.Select(p => new SagaEventDescription(
                                    DescriptionHelpers.GetTypeName(p.MessageType),
                                    p.MessageType.FullName))
                                .ToList(),
                        transition.Send.IsEmpty
                            ? null
                            : transition
                                .Send.Select(s => new SagaEventDescription(
                                    DescriptionHelpers.GetTypeName(s.MessageType),
                                    s.MessageType.FullName))
                                .ToList()));
            }

            states.Add(
                new SagaStateDescription(
                    state.Urn,
                    stateName,
                    state.IsInitial,
                    state.IsFinal,
                    state.OnEntry is not null
                        ? new SagaLifeCycleDescription(
                            state.OnEntry.Publish.IsEmpty
                                ? null
                                : state
                                    .OnEntry.Publish.Select(p => new SagaEventDescription(
                                        DescriptionHelpers.GetTypeName(p.MessageType),
                                        p.MessageType.FullName))
                                    .ToList(),
                            state.OnEntry.Send.IsEmpty
                                ? null
                                : state
                                    .OnEntry.Send.Select(s => new SagaEventDescription(
                                        DescriptionHelpers.GetTypeName(s.MessageType),
                                        s.MessageType.FullName))
                                    .ToList())
                        : null,
                    state.Response is not null
                        ? new SagaResponseDescription(
                            DescriptionHelpers.GetTypeName(state.Response.EventType),
                            state.Response.EventType.FullName)
                        : null,
                    transitions));
        }

        return new SagaDescription(
            Urn,
            Name,
            DescriptionHelpers.GetTypeName(StateType),
            StateType.FullName,
            Consumer.Name,
            states,
            Configuration?.Source);
    }

    /// <summary>
    /// Creates a saga instance using a fluent configuration delegate instead of subclassing.
    /// </summary>
    /// <typeparam name="T">The saga state type, which must derive from <see cref="SagaStateBase"/>.</typeparam>
    /// <param name="configure">A delegate that defines states, transitions, and events for the saga.</param>
    /// <returns>A fully configured <see cref="Saga{TState}"/> instance.</returns>
    public static Saga<T> Create<T>(Action<ISagaDescriptor<T>> configure) where T : SagaStateBase
    {
        return new FluentSaga<T>(configure);
    }

    internal sealed class FluentSaga<TState>(Action<ISagaDescriptor<TState>> configure)
        : Saga<TState>
        where TState : SagaStateBase
    {
        protected override void Configure(ISagaDescriptor<TState> descriptor)
        {
            configure(descriptor);
        }
    }
}

/// <summary>
/// Strongly-typed saga base class that manages state of type <typeparamref name="TState"/> and routes incoming
/// messages through a configured state machine.
/// </summary>
/// <typeparam name="TState">The saga state type, which must derive from <see cref="SagaStateBase"/>.</typeparam>
/// <remarks>
/// Subclass this type and override <see cref="Configure"/> to define states, transitions, and side-effects.
/// The saga runtime loads or creates <typeparamref name="TState"/>, applies transitions, and persists the
/// state after each message is processed. When a final state is reached, the saga state is deleted and an
/// optional response is sent back to the originator.
/// </remarks>
public abstract partial class Saga<TState> : Saga where TState : SagaStateBase
{
    // TODO -> this should go into a diagnostic listener
    private ILogger<Saga<TState>>? _logger;

    private readonly Action<ISagaDescriptor<TState>> _configure;

    /// <summary>
    /// Creates a new saga instance using the provided configuration delegate to define the state machine.
    /// </summary>
    /// <param name="configure">A delegate that defines states, transitions, and events for the saga.</param>
    protected Saga(Action<ISagaDescriptor<TState>> configure)
    {
        _configure = configure;
    }

    /// <summary>
    /// Creates a new saga instance that uses the <see cref="Configure"/> method to define the state machine.
    /// </summary>
    protected Saga()
    {
        _configure = Configure;
    }

    private Dictionary<string, SagaState>? _states;

    private SagaState _initialState = null!;

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Thrown when the saga has not been initialized.</exception>
    public override IReadOnlyDictionary<string, SagaState> States => _states ?? throw ThrowHelper.SagaNotInitialized();

    /// <inheritdoc />
    public override Type StateType => typeof(TState);

    internal override SagaStateBase CopyStateAsStored(SagaStateBase state)
        => CopyState((TState)state);

    /// <summary>
    /// Defines the saga state machine by configuring states, transitions, and side-effects on the provided descriptor.
    /// </summary>
    /// <param name="descriptor">The descriptor used to declare states and transitions.</param>
    protected abstract void Configure(ISagaDescriptor<TState> descriptor);

    /// <inheritdoc />
    public override async Task<bool> HandleEvent(IConsumeContext context)
    {
        if (_states is null)
        {
            throw ThrowHelper.SagaNotInitialized();
        }

        var ct = context.CancellationToken;

        var @event = context.GetMessage();

        using var _ = OpenTelemetry.Source.StartActivity($"{Name} process {@event!.GetType().Name}");

        var feature = context.GetSagaFeature();
        feature.State = null;
        feature.Outcome = SagaOutcome.Ignored;
        feature.PreviousState = null;
        feature.SagaId = null;

        TState? state;
        if (context.TryGetSagaId(@event, out var correlationId))
        {
            feature.SagaId = correlationId;
            state = await LoadStateAsync(correlationId, context, ct).ConfigureAwait(false);
            if (state is null)
            {
                return HandleMissingInstance(@event, correlationId);
            }

            feature.PreviousState = state.State;
            _logger!.LoadedSagaStateForCorrelationId(Name, correlationId);

            // Only a state with OnAnyReply or OnReply<AcknowledgedEvent> handles the acknowledgement of a
            // command. In any other state it is discarded here, before the transition, so the state is
            // not changed, its on-entry actions do not run again and nothing is saved.
            if (@event is AcknowledgedEvent
                && FindTransition(GetCurrentState(state), typeof(AcknowledgedEvent), context, out var _) is null)
            {
                _logger!.DiscardedAcknowledgement(Name, state.Id, state.State);
                return true;
            }
        }
        else if (await LoadConflictedInstanceAsync(context, ct).ConfigureAwait(false)
            is { } existing)
        {
            state = existing;
            feature.SagaId = state.Id;
            feature.PreviousState = state.State;
            _logger!.LoadedSagaStateForCorrelationId(Name, state.Id);
        }
        else
        {
            state = CreateState(@event, context);
            feature.SagaId = state.Id;

            _logger!.CreatedSagaState(Name, state.Id);

            await OnEnterStateAsync(state, _initialState, context).ConfigureAwait(false);

            // Schedule timeout if configured
            if (Configuration.Timeout is { } timeout)
            {
                var bus = context.GetBus();

                var timeProvider = context.Services.GetService<TimeProvider>() ?? TimeProvider.System;

                var scheduledTime = timeProvider.GetUtcNow().Add(timeout);

                var result = await bus
                    .ScheduleSendAsync(new SagaTimedOutEvent(state.Id), scheduledTime, ct)
                    .ConfigureAwait(false);

                if (result.Token is not null)
                {
                    state.TimeoutToken = result.Token;
                    feature.NewTimeoutToken = result.Token;
                }
            }
        }

        feature.State = state;
        await OnHandleTransitionAsync(state, @event, context).ConfigureAwait(false);

        if (_states.TryGetValue(state.State, out var nextState))
        {
            await OnEnterStateAsync(state, nextState, context).ConfigureAwait(false);

            if (nextState.IsFinal)
            {
                return true;
            }
        }

        using var __ = OpenTelemetry.Source.StartActivity($"{Name} persist");

        await feature.Store.SaveAsync(this, state, ct).ConfigureAwait(false);
        feature.Outcome = SagaOutcome.Saved;

        return true;
    }

    /// <summary>
    /// Creates a new saga state instance from the initiating event, setting the initial state and capturing
    /// the reply address and correlation identifier for request-reply flows.
    /// </summary>
    /// <param name="event">The event that initiates the saga.</param>
    /// <param name="context">The consume context providing headers, reply address, and correlation data.</param>
    /// <returns>A new <typeparamref name="TState"/> instance positioned at the initial state.</returns>
    /// <exception cref="SagaExecutionException">
    /// Thrown when no transition is defined for the event type in the initial state, or when the transition
    /// lacks a state factory.
    /// </exception>
    protected virtual TState CreateState(object @event, IConsumeContext context)
    {
        var eventType = @event.GetType();

        using var _ = OpenTelemetry.Source.StartActivity($"{Name} create {eventType.Name}");

        if (!_initialState.Transitions.TryGetValue(eventType, out var transition))
        {
            throw new SagaExecutionException(
                this,
                $"No transition defined for event '{eventType.Name}' in state '{_initialState.State}'.");
        }

        if (transition.StateFactory is null)
        {
            throw new SagaExecutionException(
                this,
                $"No state factory defined for event '{eventType.Name}' in state '{_initialState.State}'.");
        }

        var state = (TState)transition.StateFactory(@event);
        state.State = _initialState.State;

        // we set the reply endpoint of the message into the saga context data. This way a user
        // can request a saga like a normal request reply and will get a response once the saga is
        // completed.
        state.Metadata.Set(SagaContextData.ReplyAddress, context.ResponseAddress?.ToString());
        state.Metadata.Set(SagaContextData.CorrelationId, context.CorrelationId);
        state.Metadata.Set(SagaContextData.ReplyConversationId, context.ConversationId);
        state.Metadata.Set(SagaContextData.ReplyCausationId, context.MessageId);

        return state;
    }

    /// <summary>
    /// Executes the transition logic for the given event in the saga's current state, updating the state
    /// and dispatching any configured publish or send side-effects.
    /// </summary>
    /// <remarks>
    /// The method walks the event type hierarchy to find a matching transition, allowing base-type transitions
    /// to serve as catch-all handlers. After the transition action mutates the state, configured publish
    /// and send events are dispatched.
    /// </remarks>
    /// <typeparam name="TEvent">The type of the incoming event.</typeparam>
    /// <param name="state">The current saga state instance.</param>
    /// <param name="event">The event triggering the transition.</param>
    /// <param name="context">The consume context providing runtime services and cancellation.</param>
    /// <exception cref="SagaExecutionException">Thrown when no transition is defined for the event type in the current state.</exception>
    protected virtual async Task OnHandleTransitionAsync<TEvent>(TState state, TEvent @event, IConsumeContext context)
        where TEvent : notnull
    {
        var ct = context.CancellationToken;

        var eventType = @event.GetType();

        var currentState = GetCurrentState(state);

        using var _ = OpenTelemetry.Source.StartActivity($"{Name} transition {eventType.Name}");

        if (FindTransition(currentState, eventType, context, out var transitionEventType) is not { } transition)
        {
            throw new SagaExecutionException(
                this,
                $"No transition defined for event '{eventType.Name}' in state '{currentState.State}'.");
        }

        _logger!.TransitioningState(Name, currentState.State, transitionEventType.Name);

        transition.Action(state, @event);
        state.State = transition.TransitionTo;

        PublishEvents(context, transition.Publish, state);
        SendEvents(context, transition.Send, state);
    }

    /// <summary>
    /// Finds the transition of a state for an event type, falling back to the transitions of its base types.
    /// A fault does not select the transition of <c>OnAnyReply</c>.
    /// </summary>
    /// <param name="state">The state whose transitions are searched.</param>
    /// <param name="eventType">The CLR type of the event.</param>
    /// <param name="context">The consume context that tells whether the event is a fault.</param>
    /// <param name="transitionEventType">The event type the found transition is registered for.</param>
    /// <returns>The transition, or <see langword="null"/> if the state has none for the event.</returns>
    private static SagaTransition? FindTransition(
        SagaState state,
        Type eventType,
        IConsumeContext context,
        out Type transitionEventType)
    {
        // A transition for a base type handles the derived event, and OnAnyReply is registered for object,
        // the last base type.
        SagaTransition? transition;
        while (!state.Transitions.TryGetValue(eventType, out transition) && eventType.BaseType is not null)
        {
            eventType = eventType.BaseType;
        }

        // OnAnyReply handles successful replies only. A fault is handled by OnFault.
        if (eventType == typeof(object)
            && transition?.TransitionKind is SagaTransitionKind.Reply
            && context.Headers.GetMessageKind() == MessageKind.Fault)
        {
            transition = null;
        }

        transitionEventType = eventType;
        return transition;
    }

    /// <summary>
    /// Performs state-entry logic when the saga transitions into a new state, including dispatching
    /// on-entry events and handling final-state completion (response and state deletion).
    /// </summary>
    /// <remarks>
    /// When entering a final state, this method sends the configured response back to the originator
    /// (if a reply address was captured) and deletes the persisted saga state from the store. The
    /// timeout of the saga is cancelled after the saga transaction is committed.
    /// </remarks>
    /// <param name="state">The current saga state instance.</param>
    /// <param name="nextState">The state definition being entered.</param>
    /// <param name="context">The consume context providing runtime services and cancellation.</param>
    protected virtual async Task OnEnterStateAsync(TState state, SagaState nextState, IConsumeContext context)
    {
        using var _ = OpenTelemetry.Source.StartActivity($"{Name} enter {nextState.State}");

        var ct = context.CancellationToken;

        _logger!.EnteringState(Name, nextState.State);

        if (nextState.OnEntry is { } onEntry)
        {
            PublishEvents(context, onEntry.Publish, state);
            SendEvents(context, onEntry.Send, state);
        }

        if (nextState.IsFinal)
        {
            if (state.TimeoutToken is { } timeoutToken)
            {
                // The first dispatch, so that a later one that fails does not keep the timeout.
                context
                    .GetSagaFeature()
                    .PendingDispatches
                    .Insert(0, (bus, ct) => CancelTimeoutAsync(bus, timeoutToken, state.Id, ct));
            }

            if (nextState.Response is not null
                && state.Metadata.TryGet(SagaContextData.ReplyAddress, out var replyTo)
                && state.Metadata.TryGet(SagaContextData.CorrelationId, out var correlationId)
                && Uri.TryCreate(replyTo, UriKind.Absolute, out var replyAddress))
            {
                using var __ = OpenTelemetry.Source.StartActivity($"{Name} reply");

                var response = nextState.Response.Factory(state);

                state.Metadata.TryGet(SagaContextData.ReplyConversationId, out var conversationId);
                state.Metadata.TryGet(SagaContextData.ReplyCausationId, out var causationId);

                var options = new ReplyOptions
                {
                    Headers = [],
                    ReplyAddress = replyAddress,
                    CorrelationId = correlationId,
                    ConversationId = conversationId,
                    CausationId = causationId
                };

                _logger!.ReplyingToSaga(Name, correlationId, replyTo, response.GetType().Name);

                // we do not add the saga-id header to the response, as the saga is already
                // finished
                context.GetSagaFeature().PendingDispatches.Add((bus, ct) => bus.ReplyAsync(response, options, ct));
            }

            var feature = context.GetSagaFeature();

            // A new instance is saved before its delete, so that the store reports one that
            // exists already.
            if (feature.PreviousState is null)
            {
                await feature.Store.SaveAsync(this, state, ct).ConfigureAwait(false);
            }

            await feature.Store.DeleteAsync(this, state.Id, ct).ConfigureAwait(false);
            feature.Outcome = SagaOutcome.Removed;

            // TODO this needs to be done differently
            // var cleanup = context.Services.GetRequiredService<ISagaCleanup>();
            // await cleanup.CleanupAsync(context.Saga, state, ct);

            _logger!.SagaCompleted(Name, state.Id);
        }
    }

    /// <summary>
    /// Resolves the <see cref="SagaState"/> definition that corresponds to the saga instance's current state name.
    /// </summary>
    /// <param name="state">The saga state instance whose <see cref="SagaStateBase.State"/> name is looked up.</param>
    /// <returns>The matching <see cref="SagaState"/> definition.</returns>
    /// <exception cref="SagaExecutionException">Thrown when no state definition is found for the current state name.</exception>
    protected virtual SagaState GetCurrentState(TState state)
    {
        if (!_states!.TryGetValue(state.State, out var currentState))
        {
            throw new SagaExecutionException(this, $"No state found for state '{state.State}'.");
        }

        return currentState;
    }

    /// <summary>
    /// Loads a previously persisted saga state from the saga store using the correlation identifier.
    /// </summary>
    /// <param name="correlationId">The unique identifier correlating the incoming message to an existing saga instance.</param>
    /// <param name="context">The consume context providing access to the saga store and runtime services.</param>
    /// <param name="ct">A token to cancel the asynchronous operation.</param>
    /// <returns>
    /// The loaded <typeparamref name="TState"/> instance, or <see langword="null"/> if no persisted state
    /// exists for the given correlation identifier.
    /// </returns>
    protected virtual async Task<TState?> LoadStateAsync(
        Guid correlationId,
        IConsumeContext context,
        CancellationToken ct)
    {
        var store = context.GetSagaFeature().Store;
        return await store.LoadAsync<TState>(this, correlationId, ct).ConfigureAwait(false);
    }

    // The instance that an earlier run of this delivery tried to create, when the step is repeated
    // after a conflict. Null when it is gone, or when there was no such run.
    private async Task<TState?> LoadConflictedInstanceAsync(
        IConsumeContext context,
        CancellationToken ct)
        => context.Features.Get<RetryFeature>()
            is { RepeatedConflict: not null, CreatedSagaId: { } id }
                ? await LoadStateAsync(id, context, ct).ConfigureAwait(false)
                : null;

    private bool HandleMissingInstance(object @event, Guid correlationId)
    {
        // a timeout can race its cancellation when the saga completes
        if (@event is SagaTimedOutEvent)
        {
            _logger!.IgnoredTimeoutForMissingInstance(Name, correlationId);
            return false;
        }

        // the saga ended, for example when it sent the command on its transition into a final state
        if (@event is AcknowledgedEvent)
        {
            _logger!.DiscardedAcknowledgementWithoutState(Name, correlationId);
            return false;
        }

        var eventType = @event.GetType();

        // a message correlated by the saga-id header is delivered to every saga with a matching route
        if (@event is not ICorrelatable { CorrelationId: not null })
        {
            _logger!.IgnoredHeaderCorrelatedEventForMissingInstance(Name, correlationId, eventType.Name);
            return false;
        }

        if (Configuration.MissingInstanceBehavior is SagaMissingInstanceBehavior.Ignore)
        {
            _logger!.IgnoredEventForMissingInstance(Name, correlationId, eventType.Name);
            return false;
        }

        _logger!.SagaInstanceNotFound(Name, correlationId, eventType.Name);
        throw ThrowHelper.SagaInstanceNotFound(this, eventType, correlationId);
    }

    internal override async ValueTask CancelUncommittedTimeoutAsync(
        IServiceProvider services,
        string token,
        Guid sagaId)
    {
        try
        {
            var scope = services.CreateAsyncScope();
            await using var scopeDisposal = scope.ConfigureAwait(false);
            var store = scope.ServiceProvider.GetRequiredService<ISagaStore>();
            var stored = await store
                .LoadAsync<TState>(this, sagaId, CancellationToken.None)
                .ConfigureAwait(false);

            // An attempt can also fail after its creating step is committed.
            if (stored?.TimeoutToken != token)
            {
                var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
                await CancelTimeoutAsync(bus, token, sagaId, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger?.FailedToCancelScheduledMessage(ex, token, Name, sagaId);
        }
    }

    private async ValueTask CancelTimeoutAsync(
        IMessageBus bus,
        string token,
        Guid sagaId,
        CancellationToken ct)
    {
        try
        {
            await bus.CancelScheduledMessageAsync(token, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.FailedToCancelScheduledMessage(ex, token, Name, sagaId);
        }
    }

    private void PublishEvents(IConsumeContext context, ImmutableArray<SagaEventPublish> publish, TState state)
    {
        if (publish.Length == 0)
        {
            return;
        }

        using var _ = OpenTelemetry.Source.StartActivity();

        foreach (var trigger in publish)
        {
            var message = trigger.Factory(context, state);

            if (message is null)
            {
                continue;
            }

            var options = trigger.Options.ConfigureOptions is { } configureOptions
                ? configureOptions(context, state)
                : PublishOptions.Default;

            if (options.Headers == null)
            {
                options = options with { Headers = [] };
            }

            var eventType = context.Runtime.GetMessageType(message.GetType());
            var endpoint = context.Runtime.GetPublishEndpoint(eventType);
            var replyEndpoint = _replyAddresses?.GetValueOrDefault(endpoint.Transport);

            options = options with { FaultEndpoint = replyEndpoint };

            options.Headers.Set(SagaContextData.SagaId, state.Id.ToString("D"));

            _logger!.PublishingEvent(Name, message.GetType().Name);

            context.GetSagaFeature().PendingDispatches.Add((bus, ct) => bus.PublishAsync(message, options, ct));
        }
    }

    private void SendEvents(IConsumeContext context, ImmutableArray<SagaEventSend> sends, TState state)
    {
        if (sends.Length == 0)
        {
            return;
        }

        using var _ = OpenTelemetry.Source.StartActivity();

        foreach (var trigger in sends)
        {
            var message = trigger.Factory(context, state);

            if (message is null)
            {
                continue;
            }

            var options = trigger.Options.ConfigureOptions is { } configureOptions
                ? configureOptions(context, state)
                : SendOptions.Default;

            if (options.Headers == null)
            {
                options = options with { Headers = [] };
            }

            var requestType = context.Runtime.GetMessageType(message.GetType());
            var endpoint = context.Runtime.GetSendEndpoint(requestType);

            // Route replies and faults to the saga's reply endpoint, where the saga's reply routes
            // correlate them by the saga header.
            var replyEndpoint = _replyAddresses?.GetValueOrDefault(endpoint.Transport);
            options = options with { ReplyEndpoint = replyEndpoint, FaultEndpoint = replyEndpoint };

            options.Headers.Set(SagaContextData.SagaId, state.Id.ToString("D"));

            _logger!.SendingEvent(Name, message.GetType().Name);

            context.GetSagaFeature().PendingDispatches.Add((bus, ct) => bus.SendAsync(message, options, ct));
        }
    }
}

file static class Extensions
{
    public static bool TryGetSagaId(this IConsumeContext context, object? message, out Guid correlationId)
    {
        if (message is ICorrelatable { CorrelationId: not null } correlatable)
        {
            correlationId = correlatable.CorrelationId.Value;
            return true;
        }

        if (context.Headers.TryGet(SagaContextData.SagaId, out var headerId)
            && Guid.TryParse(headerId, out correlationId))
        {
            return true;
        }

        correlationId = Guid.Empty;
        return false;
    }
}

internal static partial class Logs
{
    [LoggerMessage(LogLevel.Information, "Created saga state {SagaName} {SagaId}")]
    public static partial void CreatedSagaState(this ILogger logger, string sagaName, Guid sagaId);

    [LoggerMessage(LogLevel.Information, "Loaded saga state for correlation ID {SagaName} {CorrelationId}")]
    public static partial void LoadedSagaStateForCorrelationId(
        this ILogger logger,
        string sagaName,
        Guid correlationId);

    [LoggerMessage(LogLevel.Information, "Entering state {SagaName} {State}")]
    public static partial void EnteringState(this ILogger logger, string sagaName, string state);

    [LoggerMessage(LogLevel.Information, "Transitioning state {SagaName} {State} by event {Event}")]
    public static partial void TransitioningState(this ILogger logger, string sagaName, string state, string @event);

    [LoggerMessage(LogLevel.Information, "Publishing event {SagaName} {Event}")]
    public static partial void PublishingEvent(this ILogger logger, string sagaName, string @event);

    [LoggerMessage(LogLevel.Information, "Sending event {SagaName} {Event}")]
    public static partial void SendingEvent(this ILogger logger, string sagaName, string @event);

    [LoggerMessage(LogLevel.Information, "Replying to saga {SagaName} {CorrelationId} {ReplyTo} {Response}")]
    public static partial void ReplyingToSaga(
        this ILogger logger,
        string sagaName,
        string correlationId,
        string replyTo,
        string response);

    [LoggerMessage(LogLevel.Information, "Saga completed {SagaName} {SagaId}")]
    public static partial void SagaCompleted(this ILogger logger, string sagaName, Guid sagaId);

    [LoggerMessage(LogLevel.Debug, "Discarded an acknowledgement that no transition handles {SagaName} {SagaId} {State}")]
    public static partial void DiscardedAcknowledgement(this ILogger logger, string sagaName, Guid sagaId, string state);

    [LoggerMessage(LogLevel.Debug, "Discarded an acknowledgement for a saga without state {SagaName} {SagaId}")]
    public static partial void DiscardedAcknowledgementWithoutState(this ILogger logger, string sagaName, Guid sagaId);

    [LoggerMessage(
        LogLevel.Warning,
        "No instance of saga {SagaName} exists for correlation ID {CorrelationId}. The event {Event} faults.")]
    public static partial void SagaInstanceNotFound(
        this ILogger logger,
        string sagaName,
        Guid correlationId,
        string @event);

    [LoggerMessage(
        LogLevel.Information,
        "No instance of saga {SagaName} exists for correlation ID {CorrelationId}. The event {Event} is ignored.")]
    public static partial void IgnoredEventForMissingInstance(
        this ILogger logger,
        string sagaName,
        Guid correlationId,
        string @event);

    [LoggerMessage(
        LogLevel.Debug,
        "No instance of saga {SagaName} exists for correlation ID {CorrelationId}. "
            + "The event {Event} is ignored because its saga-id header can belong to another saga.")]
    public static partial void IgnoredHeaderCorrelatedEventForMissingInstance(
        this ILogger logger,
        string sagaName,
        Guid correlationId,
        string @event);

    [LoggerMessage(
        LogLevel.Debug,
        "No instance of saga {SagaName} exists for correlation ID {CorrelationId}. "
            + "The timeout is ignored because the saga already completed.")]
    public static partial void IgnoredTimeoutForMissingInstance(
        this ILogger logger,
        string sagaName,
        Guid correlationId);

    [LoggerMessage(LogLevel.Warning, "Failed to cancel scheduled message {Token} for saga {SagaName} ({SagaId})")]
    public static partial void FailedToCancelScheduledMessage(
        this ILogger logger,
        Exception ex,
        string token,
        string sagaName,
        Guid sagaId);
}
