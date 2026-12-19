using System.Collections.Immutable;

namespace Mocha.Testing;

internal static class TimelineIndex
{
    public static ImmutableArray<TrackedMessage> Dispatched(
        ImmutableArray<TrackedMessage> timeline,
        TimelineFacts facts)
        => [.. timeline.Where(m => m.Stage == MessageStage.Dispatched
            && !(m.MessageId is { } id
                && facts.OutboxStates.TryGetValue(id, out var state)
                && state == MessageDeliveryKind.OutboxRolledBack))];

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

    public static TimelineFacts Facts(IEnumerable<TrackedMessage> events)
    {
        var states = new Dictionary<string, MessageDeliveryKind>(StringComparer.Ordinal);
        var sent = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in events)
        {
            if (item.MessageId is not { } id)
            {
                continue;
            }

            switch (item.Delivery)
            {
                case MessageDeliveryKind.TransportSent:
                    sent.Add(id);
                    break;

                case MessageDeliveryKind.OutboxStaged
                    or MessageDeliveryKind.OutboxCommitted
                    or MessageDeliveryKind.OutboxRolledBack
                    or MessageDeliveryKind.OutboxOutcomeUnknown:
                    states[id] = item.Delivery.Value;
                    break;
            }
        }

        return new TimelineFacts(states, sent);
    }
}

internal interface ITimelineFacts
{
    TimelineFacts Facts { get; }
}

internal sealed record TimelineFacts(
    Dictionary<string, MessageDeliveryKind> OutboxStates,
    HashSet<string> Sent);
