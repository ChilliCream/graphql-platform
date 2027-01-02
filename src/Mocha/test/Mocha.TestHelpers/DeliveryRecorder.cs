using System.Text;

namespace Mocha.TestHelpers;

public sealed record DeliveryFact(
    int Sequence,
    MessageDeliveryKind Kind,
    string? MessageId,
    Uri? Address,
    Exception? Exception,
    string? Token,
    DateTimeOffset? ScheduledTime,
    bool HasContext,
    string? DeliveryId,
    string? Broker,
    ParkedDeliveryKind? Parked,
    DateTimeOffset? DueTime,
    string? Consumer)
{
    public bool MayBeDelivered { get; init; }

    public bool IsDeliveryIdCreatedOnReceive { get; init; }

    /// <summary>
    /// Gets the path of a queue address from <c>/q/</c> on, without the virtual host before it.
    /// </summary>
    public static string GetQueue(Uri address)
    {
        var path = address.AbsolutePath;
        var start = path.LastIndexOf("/q/", StringComparison.Ordinal);
        return start < 0 ? path : path[start..];
    }

    public string? Queue => Address is null ? null : GetQueue(Address);

    public override string ToString()
        => $"#{Sequence} {Kind} message={MessageId} queue={Queue} token={Token} "
            + $"error={Exception?.GetType().Name}";
}

public sealed class DeliveryRecorder : MessagingDiagnosticEventListener, IMessageDeliveryObserver
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    private readonly object _sync = new();
    private readonly List<DeliveryFact> _facts = [];
    private readonly List<Waiter> _waiters = [];

    public IReadOnlyList<DeliveryFact> Facts
    {
        get
        {
            lock (_sync)
            {
                return [.. _facts];
            }
        }
    }

    public void OnDelivery(in MessageDeliveryEvent delivery)
    {
        lock (_sync)
        {
            _facts.Add(
                new DeliveryFact(
                    _facts.Count,
                    delivery.Kind,
                    delivery.Envelope?.MessageId,
                    delivery.Address,
                    delivery.Exception,
                    delivery.Token,
                    delivery.Envelope?.ScheduledTime,
                    delivery.Context is not null,
                    delivery.DeliveryId,
                    delivery.Broker,
                    delivery.Parked,
                    delivery.DueTime,
                    delivery.Consumer?.Name)
                {
                    MayBeDelivered = delivery.MayBeDelivered,
                    IsDeliveryIdCreatedOnReceive = delivery.IsDeliveryIdCreatedOnReceive
                });

            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_waiters[i].Condition(_facts))
                {
                    _waiters[i].Completion.TrySetResult();
                    _waiters.RemoveAt(i);
                }
            }
        }
    }

    public IReadOnlyList<DeliveryFact> Of(params MessageDeliveryKind[] kinds)
        => [.. Facts.Where(f => kinds.Contains(f.Kind))];

    public async Task WaitAsync(
        Func<IReadOnlyList<DeliveryFact>, bool> condition,
        CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_sync)
        {
            if (condition(_facts))
            {
                return;
            }

            _waiters.Add(new Waiter(condition, completion));
        }

        try
        {
            await completion.Task.WaitAsync(s_timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(Describe());
        }
    }

    public Task WaitAsync(MessageDeliveryKind kind, int count, CancellationToken cancellationToken)
        => WaitAsync(facts => facts.Count(f => f.Kind == kind) >= count, cancellationToken);

    public Task WaitAsync(
        MessageDeliveryKind kind,
        string queue,
        int count,
        CancellationToken cancellationToken)
        => WaitAsync(
            facts => facts.Count(f => f.Kind == kind && f.Queue == queue) >= count,
            cancellationToken);

    private string Describe()
    {
        var output = new StringBuilder("The expected delivery facts were not observed. Observed:");

        foreach (var fact in Facts)
        {
            output.AppendLine().Append("  ").Append(fact);
        }

        return output.ToString();
    }

    private sealed record Waiter(
        Func<IReadOnlyList<DeliveryFact>, bool> Condition,
        TaskCompletionSource Completion);
}
