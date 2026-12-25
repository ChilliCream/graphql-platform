using System.Diagnostics;
using Foam.Workloads;
using static Foam.Workloads.EntryWorkload;

namespace Foam.ScaleTests;

/// <summary>
/// Compares the same successful three-step operation at the same result boundary.
/// </summary>
internal static class RuntimeMeasurements
{
    public static async Task RunAsync()
    {
        var entry = new Entry(42);
        foreach (var suspend in new[] { false, true })
        {
            var request = new ReadEntry(entry, suspend);
            var plan = request.BuildFluent();
            var iterations = suspend ? 25_000 : 250_000;
            Console.WriteLine($"{iterations:N0} calls, suspend = {suspend}");
            await MeasureAsync("Handwritten", () => DirectAsync(request), iterations, entry);
            await MeasureAsync("Build and run", () => RunPlanAsync(request.BuildFluent()), iterations, entry);
            await MeasureAsync("Reused plan", () => RunPlanAsync(plan), iterations, entry);
            await MeasureAsync("Generated", () => RunPlanAsync(request), iterations, entry);

        }
    }

    private static async Task MeasureAsync(
        string label,
        Func<ValueTask<Result<Entry>>> run,
        int iterations,
        Entry expected)
    {
        for (var i = 0; i < 2_000; i++)
        {
            await run();
        }

        var bytes = GC.GetTotalAllocatedBytes(precise: true);
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < iterations; i++)
        {
            var result = await run();
            if (!ReferenceEquals(result.Value, expected))
            {
                throw new InvalidOperationException($"Incorrect result from {label}.");
            }
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - bytes;
        Console.WriteLine($"{label,-16} {elapsed.TotalNanoseconds / iterations,10:N1} ns/op {allocated / (double)iterations,8:N1} B/op");
    }
}
