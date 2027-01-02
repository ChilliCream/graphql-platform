namespace Foam.Resilience;

public abstract partial class Schedule
{
    // A branch allows an attempt after a wait of at least Delay and at most Latest. Delay can exceed
    // Latest; a cap or jitter further out may still shorten it.
    internal readonly record struct Grant(TimeSpan Delay, TimeSpan Latest);

    private sealed class RecursSchedule(int retries) : Schedule
    {
        internal override Grant[] Grants(int index, TimeSpan elapsed, Random random)
            => index < retries ? [new(TimeSpan.Zero, TimeSpan.MaxValue)] : [];
    }

    private sealed class SpacedSchedule(TimeSpan interval) : Schedule
    {
        internal override Grant[] Grants(int index, TimeSpan elapsed, Random random)
            => [new(interval, TimeSpan.MaxValue)];
    }

    private sealed class ExponentialSchedule(TimeSpan initial) : Schedule
    {
        internal override Grant[] Grants(int index, TimeSpan elapsed, Random random)
        {
            var delay =
                index >= 63 || initial.Ticks > (long.MaxValue >> index)
                    ? TimeSpan.MaxValue
                    : TimeSpan.FromTicks(initial.Ticks << index);
            return [new(delay, TimeSpan.MaxValue)];
        }
    }

    private sealed class CappedSchedule(Schedule source, TimeSpan maximum) : Schedule
    {
        internal override Grant[] Grants(int index, TimeSpan elapsed, Random random)
            => Array.ConvertAll(
                source.Grants(index, elapsed, random),
                grant => grant.Delay > maximum ? grant with { Delay = maximum } : grant);
    }

    private sealed class JitteredSchedule(Schedule source) : Schedule
    {
        internal override Grant[] Grants(int index, TimeSpan elapsed, Random random)
        {
            var grants = source.Grants(index, elapsed, random);
            var share = random.NextDouble();
            return Array.ConvertAll(
                grants,
                grant =>
                    grant with { Delay = grant.Delay - TimeSpan.FromTicks((long)(grant.Delay.Ticks / 2 * share)) });
        }
    }

    private sealed class BudgetSchedule(Schedule source, TimeSpan budget) : Schedule
    {
        internal override Grant[] Grants(int index, TimeSpan elapsed, Random random)
        {
            // The subtraction cannot overflow; the sum of elapsed and delay can.
            var latest = budget - elapsed;
            return Array.ConvertAll(
                source.Grants(index, elapsed, random),
                grant => grant.Latest > latest ? grant with { Latest = latest } : grant);
        }
    }

    private sealed class BothSchedule(Schedule left, Schedule right) : Schedule
    {
        internal override Grant[] Grants(int index, TimeSpan elapsed, Random random)
        {
            var first = left.Grants(index, elapsed, random);
            var second = right.Grants(index, elapsed, random);
            return Uncovered(
                first.SelectMany(
                    _ => second,
                    (a, b) =>
                        new Grant(a.Delay > b.Delay ? a.Delay : b.Delay, a.Latest < b.Latest ? a.Latest : b.Latest)));
        }
    }

    private sealed class EitherSchedule(Schedule left, Schedule right) : Schedule
    {
        internal override Grant[] Grants(int index, TimeSpan elapsed, Random random)
            => Uncovered([.. left.Grants(index, elapsed, random), .. right.Grants(index, elapsed, random)]);
    }

    // Orders grants by delay and drops each one that ends no later than a grant before it, so that
    // combined schedules do not collect more grants than they have branches.
    private static Grant[] Uncovered(IEnumerable<Grant> grants)
    {
        var kept = new List<Grant>();
        foreach (var grant in grants.OrderBy(grant => grant.Delay).ThenByDescending(grant => grant.Latest))
        {
            if (kept.Count == 0 || grant.Latest > kept[^1].Latest)
            {
                kept.Add(grant);
            }
        }

        return [.. kept];
    }
}
