namespace Mocha.Sagas;

/// <summary>The outcome of an individual saga delivery.</summary>
internal enum SagaOutcome
{
    /// <summary>No route selected the saga.</summary>
    NotMatched,

    /// <summary>The saga discarded the message without changing stored state.</summary>
    Ignored,

    /// <summary>The saga saved the state.</summary>
    Saved,

    /// <summary>The saga reached a final state and removed the instance.</summary>
    Removed,

    /// <summary>The saga operation failed before its transaction completed.</summary>
    Faulted
}

/// <summary>
/// Describes a saga attempt at the boundary of its store transaction.
/// An enclosing transaction or a subsequent dispatch can still fail.
/// </summary>
/// <param name="SagaName">The registered saga name.</param>
/// <param name="SagaId">The instance identifier, if known.</param>
/// <param name="PreviousState">The loaded state name, or null for a new or missing instance.</param>
/// <param name="State">The resulting state name, including the name of a removed final state.</param>
/// <param name="Outcome">The outcome of the saga operation.</param>
internal readonly record struct SagaExecutionResult(
    string SagaName,
    Guid? SagaId,
    string? PreviousState,
    string? State,
    SagaOutcome Outcome);
