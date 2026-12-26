namespace Mocha;

/// <summary>
/// A batch consume context that can be limited to a part of its messages.
/// </summary>
internal interface INarrowableBatchConsumeContext : IBatchConsumeContext
{
    /// <summary>
    /// Creates a context for the messages at <paramref name="indexes"/>, in that order. It shares
    /// the features and headers of this context, which stays unchanged.
    /// </summary>
    /// <param name="indexes">The indexes of the messages, at least one.</param>
    IBatchConsumeContext Narrow(IReadOnlyList<int> indexes);
}
