namespace Mocha.Sagas;

/// <summary>
/// A step of a saga instance, after which its state was saved or removed.
/// </summary>
public sealed class SagaStep
{
    private readonly Saga _saga;
    private readonly SagaStateBase _state;

    internal SagaStep(
        Saga saga,
        SagaStateBase state,
        SagaExecutionResult result,
        bool isCommitted)
    {
        _saga = saga;
        _state = state;
        SagaId = result.SagaId!.Value;
        From = result.PreviousState ?? StateNames.Initial;
        To = result.State!;
        IsRemoved = result.Outcome is SagaOutcome.Removed;
        IsCommitted = isCommitted;
    }

    /// <summary>
    /// The logical name of the saga.
    /// </summary>
    public string SagaName => _saga.Name;

    /// <summary>
    /// The identifier of the saga instance.
    /// </summary>
    public Guid SagaId { get; }

    /// <summary>
    /// The state before the step, which is <see cref="StateNames.Initial"/> for a new instance.
    /// </summary>
    public string From { get; }

    /// <summary>
    /// The state after the step, equal to <see cref="From"/> when the instance stayed in its state.
    /// </summary>
    public string To { get; }

    /// <summary>
    /// <c>true</c> when the instance reached a final state and its state was removed.
    /// </summary>
    public bool IsRemoved { get; }

    /// <summary>
    /// <c>false</c> when the store joined a transaction that was already open, which then decides
    /// whether the step is kept.
    /// </summary>
    public bool IsCommitted { get; }

    /// <summary>
    /// The type of the saga state.
    /// </summary>
    public Type StateType => _saga.StateType;

    /// <summary>
    /// Returns a detached copy of the state of the step, made with the serializer of the saga.
    /// It is valid to call only while the step is being reported.
    /// </summary>
    public SagaStateBase CopyState() => _saga.CopyStateAsStored(_state);
}
