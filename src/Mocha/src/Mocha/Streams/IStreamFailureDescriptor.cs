namespace Mocha;

/// <summary>
/// Configures what a stream endpoint does with a record that still fails after its retries.
/// </summary>
public interface IStreamFailureDescriptor
{
    /// <summary>
    /// Runs the record again with growing pauses until it succeeds. The later records of its partition
    /// wait, and the other partitions continue. This is the default.
    /// </summary>
    /// <returns>The descriptor for method chaining.</returns>
    IStreamFailureDescriptor Block();

    /// <summary>
    /// Writes a copy of the record to the error topic of the group and continues with the next record.
    /// After 10 records in a row without a successful one, a failed record blocks as with
    /// <see cref="Block"/> until a record succeeds.
    /// </summary>
    /// <returns>The descriptor for method chaining.</returns>
    IStreamFailureDescriptor DeadLetter();
}
