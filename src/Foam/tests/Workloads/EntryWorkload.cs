using static Foam.Flow;

namespace Foam.Workloads;

/// <summary>
/// Runs the same operations and returns the same result as the generated step.
/// </summary>
internal static class EntryWorkload
{
    public static ValueTask<Result<Entry>> RunPlanAsync(IStep<Entry> plan) => plan.RunAsync(default);

    public static async ValueTask<Result<Entry>> DirectAsync(ReadEntry message)
    {
        var first = await Fetch.ReadAsync(message.Entry, message.Suspend);
        if (Check.CheckEntry(first) is { } error)
        {
            return Error(error);
        }

        return Ok(Finish.Complete(first));
    }
}
