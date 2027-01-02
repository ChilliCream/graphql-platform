namespace Foam.Tests;

internal static class Allocations
{
    // A stray allocation on this thread (host or runtime work) lands in a single round; a real
    // per-run allocation shows in every round, so the smallest round is the cost of its runs.
    public static long MeasureSmallestRound(Func<bool> run, int iterations)
    {
        const int rounds = 8;
        for (var i = 0; i < rounds * iterations; i++)
        {
            Assert.True(run());
        }

        var minimum = long.MaxValue;
        for (var round = 0; round < rounds; round++)
        {
            var valid = true;
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < iterations; i++)
            {
                valid &= run();
            }

            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(valid);
            minimum = Math.Min(minimum, bytes);
        }

        return minimum;
    }
}
