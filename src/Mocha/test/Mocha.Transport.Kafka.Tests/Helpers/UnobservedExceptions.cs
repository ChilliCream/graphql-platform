namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// The exceptions of tasks that failed without anyone reading why.
/// </summary>
internal static class UnobservedExceptions
{
    /// <summary>
    /// Raises <see cref="TaskScheduler.UnobservedTaskException"/> for the tasks that have failed,
    /// which happens when a task is collected.
    /// </summary>
    public static async Task CollectAsync()
    {
        for (var i = 0; i < 20; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
