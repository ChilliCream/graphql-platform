using System.Diagnostics.CodeAnalysis;

namespace Mocha;

/// <summary>
/// One run of a batch handler over several records of a partition. Each record runs through its own
/// receive pipeline, which waits where its handler would run until the batch has run.
/// </summary>
/// <remarks>
/// The pipelines are started one after another. The wait for the one that is expected ends with its
/// arrival or without it, never both.
/// </remarks>
internal abstract class StreamBatch(BatchConsumer consumer) : StreamHandlerRun
{
    private readonly TaskCompletionSource _turn =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<bool>? _arrival;
    private int _isArrivalOver;

    public BatchConsumer Consumer => consumer;

    /// <summary>
    /// Whether records of the batch run again, so that their pipelines reach no handler anymore and
    /// no rule of the exception policy ends them.
    /// </summary>
    public bool RunsAgain { get; set; }

    /// <summary>
    /// Completes when the next pipeline has arrived at a handler: with <c>true</c> when its record
    /// has joined the batch, and with <c>false</c> when it waits to go to another handler.
    /// </summary>
    public Task<bool> ExpectArrival()
    {
        _isArrivalOver = 0;
        _arrival = new(TaskCreationOptions.RunContinuationsAsynchronously);

        return _arrival.Task;
    }

    /// <summary>
    /// Ends the wait for the pipeline that is expected. Returns <c>false</c> when it has arrived or
    /// the wait has ended before.
    /// </summary>
    public bool TryEndArrival() => Interlocked.Exchange(ref _isArrivalOver, 1) == 0;

    /// <summary>
    /// Keeps the pipeline of a record that is not part of the batch until the batch has run: one
    /// that goes to another handler, or one that was not waited for.
    /// </summary>
    public Task WaitForTurnAsync()
    {
        if (TryEndArrival())
        {
            _arrival!.TrySetResult(false);
        }

        return _turn.Task;
    }

    /// <summary>
    /// Lets the pipeline that is not part of the batch go to its handler, also when it asks later.
    /// </summary>
    public void GiveTurn() => _turn.SetResult();

    /// <summary>
    /// Cancels the pipeline that is not part of the batch, also when it asks later.
    /// </summary>
    public void RefuseTurn() => _turn.SetCanceled();

    /// <summary>
    /// Runs the consumer pipeline once for the records that have joined.
    /// </summary>
    public abstract Task RunAsync(BatchCompletionMode mode, CancellationToken cancellationToken);

    /// <summary>
    /// Lets the pipeline of the record at an index of the batch continue.
    /// </summary>
    public abstract void Complete(int index);

    /// <summary>
    /// Fails the pipeline of the record at an index of the batch.
    /// </summary>
    public abstract void Fault(int index, Exception exception);

    /// <summary>
    /// Cancels the pipeline of the record at an index of the batch.
    /// </summary>
    public abstract void Cancel(int index);

    protected void Joined() => _arrival!.TrySetResult(true);
}

internal sealed class StreamBatch<TEvent>(
    BatchConsumer consumer,
    Func<MessageBatch<TEvent>, StreamHandlerRun, CancellationToken, Task> run)
    : StreamBatch(consumer)
{
    private readonly List<BufferedEntry<TEvent>> _entries = [];

    /// <summary>
    /// Adds a record to the batch. Returns <c>false</c> when the record was not waited for, and
    /// otherwise a task that completes when its pipeline may continue.
    /// </summary>
    public bool TryJoin(IConsumeContext<TEvent> context, [NotNullWhen(true)] out Task? continuation)
    {
        if (!TryEndArrival())
        {
            continuation = null;
            return false;
        }

        var entry = new BufferedEntry<TEvent>(context);
        _entries.Add(entry);
        Joined();
        continuation = entry.Task;

        return true;
    }

    public override Task RunAsync(BatchCompletionMode mode, CancellationToken cancellationToken)
        => run(new MessageBatch<TEvent>(_entries, mode), this, cancellationToken);

    public override void Complete(int index) => _entries[index].Complete();

    public override void Fault(int index, Exception exception) => _entries[index].Fault(exception);

    public override void Cancel(int index) => _entries[index].Cancel();
}
