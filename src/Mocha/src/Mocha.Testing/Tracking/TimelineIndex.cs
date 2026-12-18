using System.Collections.Immutable;

namespace Mocha.Testing;

internal static class TimelineIndex
{
    public static ImmutableArray<TrackedMessage> Dispatched(ImmutableArray<TrackedMessage> timeline)
        => [.. timeline.Where(m => m.Stage == MessageStage.Dispatched)];

    public static ImmutableArray<TrackedMessage> Consumed(ImmutableArray<TrackedMessage> timeline)
    {
        var result = ImmutableArray.CreateBuilder<TrackedMessage>();
        for (var i = 0; i < timeline.Length; i++)
        {
            var item = timeline[i];
            if (item.Stage == MessageStage.Consumed && !IsOverturned(timeline, i))
            {
                result.Add(item);
            }
        }

        return result.ToImmutable();
    }

    public static ImmutableArray<TrackedMessage> Failed(ImmutableArray<TrackedMessage> timeline)
    {
        var errors = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        foreach (var item in timeline)
        {
            if (item is { Stage: MessageStage.Failed, Error: { } error })
            {
                errors.Add(error);
            }
        }

        var result = ImmutableArray.CreateBuilder<TrackedMessage>();
        foreach (var item in timeline)
        {
            if (item.Stage == MessageStage.Failed
                || (item is { Stage: MessageStage.Delivery, Error: { } error }
                    && errors.Add(error)))
            {
                result.Add(item);
            }
        }

        return result.ToImmutable();
    }

    private static bool IsOverturned(ImmutableArray<TrackedMessage> timeline, int index)
    {
        var consumed = timeline[index];
        for (var i = index + 1; i < timeline.Length; i++)
        {
            var later = timeline[i];
            if (later.Error is null || later.MessageId != consumed.MessageId)
            {
                continue;
            }

            if (later.ConsumerName is null
                ? later.Endpoint == consumed.Endpoint
                : later.ConsumerName == consumed.ConsumerName
                    && later.ConsumerType == consumed.ConsumerType)
            {
                return true;
            }
        }

        return false;
    }
}
