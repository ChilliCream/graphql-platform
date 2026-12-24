using System.ComponentModel;

namespace Foam;

/// <summary>The asynchronous operations of a 2-branch WhenAll site.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAsyncWhenAllOperations<TFirst, TSecond>
{
    /// <summary>Runs the first branch with the supplied context.</summary>
    ValueTask<Result<TFirst>> First(StepContext context);

    /// <summary>Runs the second branch with the supplied context.</summary>
    ValueTask<Result<TSecond>> Second(StepContext context);
}
