using System.ComponentModel;

namespace Foam;

/// <summary>The asynchronous operations of a 4-branch WhenAll site.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAsyncWhenAllOperations<TFirst, TSecond, TThird, TFourth>
    : IAsyncWhenAllOperations<TFirst, TSecond, TThird>
{
    /// <summary>Runs the fourth branch with the supplied context.</summary>
    ValueTask<Result<TFourth>> Fourth(StepContext context);
}
