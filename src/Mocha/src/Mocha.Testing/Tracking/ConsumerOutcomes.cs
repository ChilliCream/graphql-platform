namespace Mocha.Testing;

internal readonly record struct ConsumerOutcome(
    TrackedMessage Attempt,
    TrackedMessage? Failure,
    object? Message);

internal sealed class ConsumerOutcomes
{
    private readonly Dictionary<Delivery, List<Attempt>> _deliveries = [];

    public IReadOnlyList<ConsumerOutcome> Add(TrackedMessage item)
    {
        if (item.Endpoint is not { } endpoint)
        {
            return [];
        }

        var delivery = new Delivery(item.Host, item.Bus, endpoint, item.MessageId);
        if (item.Stage is MessageStage.ConsumeStarted
            or MessageStage.Consumed
            or MessageStage.ShortCircuited
            || Closes(item, MessageStage.ConsumeStarted))
        {
            Track(delivery, item);
            return [];
        }

        if (!_deliveries.TryGetValue(delivery, out var attempts))
        {
            return [];
        }

        List<ConsumerOutcome>? outcomes = null;
        if (item.Error is not null)
        {
            foreach (var attempt in attempts)
            {
                if ((item.ConsumerName is null || attempt.IsBy(item)) && attempt.Fail(item))
                {
                    (outcomes ??= []).Add(attempt.Resolve());
                }
            }
        }

        if (item.Stage == MessageStage.Received || Closes(item, MessageStage.ReceiveStarted))
        {
            _deliveries.Remove(delivery);
            foreach (var attempt in attempts)
            {
                if (attempt.IsDecided)
                {
                    (outcomes ??= []).Add(attempt.Resolve());
                }
            }
        }

        return (IReadOnlyList<ConsumerOutcome>?)outcomes ?? [];
    }

    private static bool Closes(TrackedMessage item, MessageStage started)
        => item.Stage == MessageStage.Failed && item.StartedAt == started;

    private void Track(Delivery delivery, TrackedMessage item)
    {
        if (!_deliveries.TryGetValue(delivery, out var attempts))
        {
            _deliveries[delivery] = attempts = [];
        }

        var index = attempts.FindIndex(a => a.IsBy(item));
        if (index < 0)
        {
            attempts.Add(new Attempt(item, null));
        }
        else if (item.Stage == MessageStage.ConsumeStarted)
        {
            attempts[index] = new Attempt(item, attempts[index].Message);
        }
        else
        {
            attempts[index].Close(item);
        }
    }

    private readonly record struct Delivery(
        string Host,
        string Bus,
        string Endpoint,
        string? MessageId);

    private sealed class Attempt(TrackedMessage started, object? message)
    {
        private TrackedMessage _event = started;
        private TrackedMessage? _failure;
        private bool _resolved;

        public object? Message { get; private set; } = started.Message ?? message;

        public bool IsDecided
            => !_resolved && (_failure is not null || _event.Stage == MessageStage.Consumed);

        public bool IsBy(TrackedMessage item)
            => item.ConsumerName == _event.ConsumerName && item.ConsumerType == _event.ConsumerType;

        public void Close(TrackedMessage item)
        {
            if (!_resolved)
            {
                _event = item;
                Message = item.Message ?? Message;
            }
        }

        public bool Fail(TrackedMessage error)
        {
            if (_resolved)
            {
                return false;
            }

            var terminal = error.Delivery is MessageDeliveryKind.RetriesExhausted
                or MessageDeliveryKind.Discarded
                or MessageDeliveryKind.DeadLettered
                or MessageDeliveryKind.Faulted
                or MessageDeliveryKind.Redelivered
                or MessageDeliveryKind.RedeliveriesExhausted;
            if (terminal)
            {
                _failure = error;
            }
            else if (_event.Stage == MessageStage.Consumed)
            {
                _failure ??= error;
            }

            return terminal;
        }

        public ConsumerOutcome Resolve()
        {
            _resolved = true;
            return new(_event, _failure, Message ?? _failure?.Message);
        }
    }
}
