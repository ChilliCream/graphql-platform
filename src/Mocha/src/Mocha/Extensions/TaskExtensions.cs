namespace Mocha;

internal static class TaskExtensions
{
    /// <summary>
    /// Returns the task and observes its failure, so that it can be given up before it has ended.
    /// </summary>
    public static TTask ObserveFailure<TTask>(this TTask task) where TTask : Task
    {
        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return task;
    }
}
