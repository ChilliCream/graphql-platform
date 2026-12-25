using Microsoft.Extensions.Logging;

namespace Mocha;

internal sealed partial class StreamProcessor<TRecord>
{
    // A receive middleware can hold a record until an earlier one has left, which waits for the
    // batch.
    private static readonly TimeSpan s_arrivalLimit = TimeSpan.FromSeconds(5);

    // Starts the pipelines of the records one after another, each once the one before it has
    // arrived at the batch handler or has ended, then runs the handler, and lets the pipelines end
    // in offset order.
    private async Task RunBatchAsync(
        StreamAssignment<TRecord> assignment,
        StreamBatchWork<TRecord> work,
        CancellationToken cancellationToken)
    {
        var batch = work.Consumer.CreateStreamBatch();
        var members = new List<(long Offset, Task<bool> Pipeline)>(work.Records.Count);
        var mode = work.Mode;

        // The record that cuts the batch short: its pipeline has failed, waits for its turn, or is
        // late.
        (long Offset, Task<bool> Pipeline)? follower = null;

        foreach (var (offset, record) in work.Records)
        {
            if (assignment.Stopping.IsCancellationRequested)
            {
                break;
            }

            var arrival = batch.ExpectArrival();
            var pipeline = _execute(record, batch, cancellationToken).AsTask();
            Task reached = Task.WhenAny(arrival, pipeline);

            if (members.Count > 0 && !reached.IsCompleted)
            {
                await reached
                    .WaitAsync(s_arrivalLimit, _timeProvider, assignment.Stopping)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

                // In one step, so that a record that arrives now joins the batch or waits for its
                // turn.
                if (!pipeline.IsCompleted && batch.TryEndArrival())
                {
                    if (!assignment.Stopping.IsCancellationRequested)
                    {
                        _logger.RecordLateForBatch(
                            _endpoint.StreamName,
                            assignment.Partition,
                            _endpoint.Group,
                            offset,
                            members.Count);
                    }

                    follower = (offset, pipeline);
                    mode = BatchCompletionMode.Forced;
                    break;
                }
            }

            await reached.ConfigureAwait(false);

            if (arrival.IsCompletedSuccessfully && arrival.Result)
            {
                members.Add((offset, pipeline));
                continue;
            }

            // Ended without arriving at a handler, for example because it has expired.
            if (pipeline.IsCompletedSuccessfully)
            {
                assignment.Finish(offset);
                continue;
            }

            follower = (offset, pipeline);
            mode = BatchCompletionMode.Forced;
            break;
        }

        var isFinished = true;
        Exception? failure = null;

        if (members.Count > 0)
        {
            // A partition that is given up starts no batch from what it has collected.
            if (assignment.Stopping.IsCancellationRequested)
            {
                await CancelAsync(batch, members).ConfigureAwait(false);
                isFinished = false;
            }
            else
            {
                (isFinished, failure) = await RunHandlerAsync(
                        assignment,
                        batch,
                        mode,
                        members,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        if (follower is var (followerOffset, followerPipeline))
        {
            // It must not run before every record in front of it is finished.
            var runs = isFinished && !assignment.Stopping.IsCancellationRequested;

            if (runs)
            {
                batch.GiveTurn();
            }
            else
            {
                // It is known now not to be part of the batch, so it does not wait for one to fill
                // again.
                assignment.RunAlone(followerOffset + 1);
                batch.RunsAgain = true;
                batch.RefuseTurn();
            }

            try
            {
                var handled = await followerPipeline.ConfigureAwait(false);

                if (runs)
                {
                    ReleaseBrake(handled, cancellationToken);
                    assignment.Finish(followerOffset);
                }
            }
            catch (Exception ex)
            {
                if (runs)
                {
                    failure = ex;
                }
            }
        }

        if (failure is null)
        {
            assignment.EndRun();
        }
        else
        {
            Fail(assignment, failure);
        }
    }

    // Returns whether every record of the batch is finished, and the exception of the first record
    // of the buffer when that one has failed on its own.
    private async Task<(bool IsFinished, Exception? Failure)> RunHandlerAsync(
        StreamAssignment<TRecord> assignment,
        StreamBatch batch,
        BatchCompletionMode mode,
        List<(long Offset, Task<bool> Pipeline)> members,
        CancellationToken cancellationToken)
    {
        Exception? error = null;

        try
        {
            await batch.RunAsync(mode, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            await CancelAsync(batch, members).ConfigureAwait(false);
            return (false, null);
        }

        if (error is not null && members.Count > 1)
        {
            // No final action applies to the batch as a whole: its records run again, one at a
            // time.
            _logger.BatchFailed(
                error,
                _endpoint.StreamName,
                assignment.Partition,
                _endpoint.Group,
                members[0].Offset,
                members[^1].Offset);
            assignment.RunAlone(members[^1].Offset + 1);
            batch.RunsAgain = true;

            // A cancellation, because one exception that is thrown through every pipeline collects
            // all their stack traces.
            for (var i = 0; i < members.Count; i++)
            {
                batch.Cancel(i);
                await ((Task)members[i].Pipeline)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            return (false, null);
        }

        Exception? failure = null;
        var finished = 0;

        for (var i = 0; i < members.Count; i++)
        {
            // Only a batch of one gets here with an error, and fails like any record.
            if (error is null)
            {
                batch.Complete(i);
            }
            else
            {
                batch.Fault(i, error);
            }

            try
            {
                await members[i].Pipeline.ConfigureAwait(false);

                // A record behind a failed one runs again, to keep the order.
                if (failure is null)
                {
                    assignment.Finish(members[i].Offset);
                    finished++;
                }
            }
            catch (Exception ex)
            {
                failure ??= ex;

                // The records behind it run again.
                batch.RunsAgain = members.Count > 1;
            }
        }

        if (finished > 0)
        {
            ReleaseBrake(batch.IsHandled, cancellationToken);
        }

        if (failure is null)
        {
            return (true, null);
        }

        if (members.Count == 1)
        {
            return (false, failure);
        }

        // The batch was handled, so the record is not failed yet. It fails when it does so on its
        // own.
        var offset = members[finished].Offset;
        _logger.RecordFailedAfterBatch(
            failure,
            _endpoint.StreamName,
            assignment.Partition,
            _endpoint.Group,
            offset);

        // All of them, so that a middleware that always fails does not cause a new batch each time.
        assignment.RunAlone(members[^1].Offset + 1);

        return (false, null);
    }

    private static async Task CancelAsync(
        StreamBatch batch,
        List<(long Offset, Task<bool> Pipeline)> members)
    {
        batch.RunsAgain = true;

        for (var i = 0; i < members.Count; i++)
        {
            batch.Cancel(i);
            await ((Task)members[i].Pipeline)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}

internal static partial class StreamBatchLogs
{
    [LoggerMessage(
        LogLevel.Warning,
        "A batch of '{Stream}' partition {Partition} failed for the group '{Group}', from offset "
        + "{First} to {Last}. Its records run again one at a time.")]
    public static partial void BatchFailed(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group,
        long first,
        long last);

    [LoggerMessage(
        LogLevel.Warning,
        "The record of '{Stream}' partition {Partition} at offset {Offset} did not reach the batch "
        + "handler in time for the group '{Group}'. The batch runs without it. Records in the "
        + "batch: {Count}.")]
    public static partial void RecordLateForBatch(
        this ILogger logger,
        string stream,
        int partition,
        string group,
        long offset,
        int count);

    [LoggerMessage(
        LogLevel.Warning,
        "The record of '{Stream}' partition {Partition} at offset {Offset} failed for the group "
        + "'{Group}' after its batch was handled. It runs again on its own.")]
    public static partial void RecordFailedAfterBatch(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group,
        long offset);
}
