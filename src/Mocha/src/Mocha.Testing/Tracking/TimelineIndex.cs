using System.Collections.Immutable;

namespace Mocha.Testing;

internal static class TimelineIndex
{
    public static ImmutableArray<TrackedMessage> Dispatched(ImmutableArray<TrackedMessage> timeline)
        => [.. timeline.Where(m => m.Stage == MessageStage.Dispatched)];

    public static ImmutableArray<TrackedMessage> Consumed(
        ImmutableArray<TrackedMessage> events,
        ImmutableArray<TrackedMessage> listed)
    {
        var outcomes = new ConsumerOutcomes();
        var consumed = new HashSet<TrackedMessage>(ReferenceEqualityComparer.Instance);
        foreach (var item in events)
        {
            foreach (var outcome in outcomes.Add(item))
            {
                if (outcome.Failure is null)
                {
                    consumed.Add(outcome.Attempt);
                }
            }
        }

        return [.. listed.Where(consumed.Contains)];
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

    public static Dictionary<string, MessageDeliveryKind> OutboxStates(
        IEnumerable<TrackedMessage> events)
    {
        var states = new Dictionary<string, MessageDeliveryKind>(StringComparer.Ordinal);
        foreach (var item in events)
        {
            if (item is
                {
                    Delivery: MessageDeliveryKind.OutboxStaged
                        or MessageDeliveryKind.OutboxCommitted
                        or MessageDeliveryKind.OutboxRolledBack
                        or MessageDeliveryKind.OutboxOutcomeUnknown,
                    MessageId: { } id
                })
            {
                states[id] = item.Delivery.Value;
            }
        }

        return states;
    }
}
