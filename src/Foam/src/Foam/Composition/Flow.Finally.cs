namespace Foam;

public static partial class Flow
{
    /// <summary>
    /// Runs cleanup on every exit after the region starts, independent of request cancellation.
    /// </summary>
    public static IStep<T> Finally<T>(this IStep<T> source, IStep<Unit> cleanup)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cleanup);

        return new FinallyStep<T>(source, cleanup);
    }
}
