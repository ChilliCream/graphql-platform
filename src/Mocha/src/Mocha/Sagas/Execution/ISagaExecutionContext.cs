using Mocha.Features;

namespace Mocha.Sagas;

/// <summary>
/// A pooled feature that provides access to the saga store during saga event processing.
/// </summary>
public class SagaFeature : IPooledFeature
{
    private Saga? _saga;

    /// <summary>
    /// Gets or sets the saga store used for persisting saga state.
    /// </summary>
    public ISagaStore Store { get; set; } = null!;

    /// <summary>
    /// The result of this attempt, or null while the store transaction is in progress.
    /// </summary>
    internal SagaExecutionResult? Result { get; private set; }

    internal SagaStateBase? State { get; set; }
    internal Guid? SagaId { get; set; }
    internal string? PreviousState { get; set; }
    internal SagaOutcome Outcome { get; set; }

    /// <summary>
    /// The token of the timeout that this attempt scheduled for a new instance, or null.
    /// </summary>
    internal string? NewTimeoutToken { get; set; }

    /// <summary>
    /// Cancels the timeout of the saga that this attempt ended, until that is done. Null otherwise.
    /// </summary>
    internal Func<IMessageBus, CancellationToken, ValueTask>? TimeoutCancellation { get; set; }

    /// <summary>
    /// The exception of the running saga step that the store calls a conflict, or null.
    /// </summary>
    internal Exception? Conflict { get; set; }

    /// <summary>
    /// Copies a saved or removed state using the configured serializer.
    /// Returns null if this attempt did not save or remove a state.
    /// </summary>
    internal TState? CaptureState<TState>() where TState : SagaStateBase
        => Result?.Outcome is SagaOutcome.Saved or SagaOutcome.Removed && State is TState state
            ? _saga!.CopyState(state)
            : null;

    internal void Begin()
    {
        _saga = null;
        Result = null;
        State = null;
        SagaId = null;
        PreviousState = null;
        Outcome = SagaOutcome.Ignored;
        Conflict = null;
        NewTimeoutToken = null;
        TimeoutCancellation = null;
    }

    internal void Complete(Saga saga, SagaOutcome outcome)
    {
        _saga = saga;
        Result = new SagaExecutionResult(
            saga.Name,
            SagaId,
            PreviousState,
            outcome is SagaOutcome.Faulted or SagaOutcome.Ignored ? PreviousState : State?.State,
            outcome);
    }

    /// <summary>
    /// Gets the messages that the saga produced in the current attempt, in the order it produced them.
    /// They are dispatched after the saga transaction is committed.
    /// </summary>
    internal List<Func<IMessageBus, CancellationToken, ValueTask>> PendingDispatches { get; } = [];

    /// <inheritdoc />
    public void Initialize(object state) => Reset();

    /// <inheritdoc />
    public void Reset()
    {
        _saga = null;
        Result = null;
        State = null;
        SagaId = null;
        PreviousState = null;
        Outcome = SagaOutcome.Ignored;
        Conflict = null;
        NewTimeoutToken = null;
        TimeoutCancellation = null;
        Store = null!;
        PendingDispatches.Clear();
    }
}

internal static class ConsumeContextSagaExtensions
{
    extension(IConsumeContext context)
    {
        public SagaFeature GetSagaFeature() => context.Features.GetOrSet<SagaFeature>();
    }
}
