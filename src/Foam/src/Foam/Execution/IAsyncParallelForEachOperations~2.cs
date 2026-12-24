using System.ComponentModel;

namespace Foam;

/// <summary>The asynchronous operation of a ParallelForEach site.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAsyncParallelForEachOperations<TItem, TResult>
{
    /// <summary>
    /// Runs the body for one item with the supplied context. Each item calls its own copy of the implementing struct.
    /// </summary>
    ValueTask<Result<TResult>> Body(TItem item, StepContext context);
}
