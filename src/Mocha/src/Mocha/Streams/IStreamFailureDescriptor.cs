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
}
