namespace Mocha;

/// <summary>
/// What happens to a record that failed.
/// </summary>
internal enum StreamFailureAction
{
    /// <summary>
    /// The record blocks its partition and runs again.
    /// </summary>
    Block,

    /// <summary>
    /// A copy of the record is written to the error topic.
    /// </summary>
    DeadLetter,

    /// <summary>
    /// The same, because an operator released the record.
    /// </summary>
    Release
}

/// <summary>
/// The failure of the first record of an assignment, and what follows from it.
/// </summary>
/// <param name="Action">What happens to the record.</param>
/// <param name="Offset">The offset of the record.</param>
/// <param name="Pause">The pause before the record runs again, when it blocks.</param>
/// <param name="Copy">The copy to write, when it does not block.</param>
internal readonly record struct StreamFailure<TRecord>(
    StreamFailureAction Action,
    long Offset,
    StreamPause Pause,
    StreamCopy<TRecord> Copy);

/// <summary>
/// A pause of a partition. The number tells it apart from an earlier one.
/// </summary>
internal readonly record struct StreamPause(TimeSpan Length, int Number);

/// <summary>
/// The dead-letter copy of a record that is to be written.
/// </summary>
/// <param name="Offset">The offset of the record.</param>
/// <param name="Record">The record.</param>
/// <param name="Failure">Why the record failed.</param>
/// <param name="CancellationToken">Cancelled when the assignment ends.</param>
internal readonly record struct StreamCopy<TRecord>(
    long Offset,
    TRecord Record,
    Exception Failure,
    CancellationToken CancellationToken);
