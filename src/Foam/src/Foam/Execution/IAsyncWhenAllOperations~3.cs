using System.ComponentModel;

namespace Foam;

/// <summary>The asynchronous operations of a 3-branch WhenAll site.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAsyncWhenAllOperations<TFirst, TSecond, TThird> : IAsyncWhenAllOperations<TFirst, TSecond>
{
    /// <summary>Runs the third branch with the supplied context.</summary>
    ValueTask<Result<TThird>> Third(StepContext context);
}
