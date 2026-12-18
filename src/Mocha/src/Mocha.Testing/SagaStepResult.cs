using System.Runtime.ExceptionServices;
using Mocha.Sagas;

namespace Mocha.Testing;

/// <summary>One delivery to an isolated saga and its recorded operations.</summary>
public interface ISagaStepResult : IRecordedMessages
{
    Guid? SagaId { get; }
    SagaOutcome Outcome { get; }
    string? PreviousStateName { get; }
    string? StateName { get; }
    Exception? Error { get; }
}

/// <summary>
/// A single delivery with detached snapshots of the affected instance and the operations it issued.
/// </summary>
public sealed class SagaStepResult<TState> : ISagaStepResult where TState : SagaStateBase
{
    internal SagaStepResult(
        Guid? sagaId,
        SagaOutcome outcome,
        TState? previousState,
        TState? state,
        IReadOnlyList<RecordedMessage> messages,
        Exception? error)
    {
        SagaId = sagaId;
        Outcome = outcome;
        PreviousState = previousState;
        State = state;
        Messages = messages;
        Error = error;
    }

    /// <inheritdoc />
    public Guid? SagaId { get; }

    /// <inheritdoc />
    public SagaOutcome Outcome { get; }

    /// <summary>Gets the state before the delivery, or null for a new or missing instance.</summary>
    public TState? PreviousState { get; }

    /// <summary>Gets the resulting state, including a removed final state.</summary>
    public TState? State { get; }

    /// <inheritdoc />
    public string? PreviousStateName => PreviousState?.State;

    /// <inheritdoc />
    public string? StateName => State?.State;

    /// <summary>Gets whether this step removed the instance.</summary>
    public bool Removed => Outcome == SagaOutcome.Removed;

    /// <inheritdoc />
    public IReadOnlyList<RecordedMessage> Messages { get; }

    /// <summary>Gets the processing or dispatch exception, if any.</summary>
    public Exception? Error { get; }

    public SagaStepResult<TState> RequireSuccess()
    {
        if (Error is { } error)
        {
            ExceptionDispatchInfo.Throw(error);
        }

        return Outcome == SagaOutcome.Faulted ? throw ThrowHelper.SagaStepFaulted(StateName) : this;
    }

    public SagaStepResult<TState> RequireHandled()
    {
        RequireSuccess();
        return Outcome is SagaOutcome.Saved or SagaOutcome.Removed
            ? this
            : throw ThrowHelper.SagaStepNotHandled(Outcome, StateName);
    }
}
