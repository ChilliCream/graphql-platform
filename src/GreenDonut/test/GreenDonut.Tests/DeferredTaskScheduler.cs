using System.Collections.Concurrent;

namespace GreenDonut;

/// <summary>
/// A task scheduler that holds queued tasks until the test runs them.
/// </summary>
internal sealed class DeferredTaskScheduler : TaskScheduler
{
    private readonly ConcurrentQueue<Task> _tasks = new();
    private Task? _inlineTask;

    /// <summary>
    /// Gets the number of tasks that wait to be run.
    /// </summary>
    public int PendingCount => _tasks.Count;

    /// <summary>
    /// Runs <paramref name="function"/> on the calling thread with this scheduler as
    /// <see cref="TaskScheduler.Current"/>, so continuations it registers are deferred.
    /// </summary>
    public T Run<T>(Func<T> function)
    {
        var task = new Task<T>(function);
        _inlineTask = task;

        try
        {
            task.RunSynchronously(this);
        }
        finally
        {
            _inlineTask = null;
        }

        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Runs the tasks that are queued when this method is called.
    /// Tasks they queue in turn wait for the next call.
    /// </summary>
    /// <returns>The number of tasks that were run.</returns>
    public int RunPending()
    {
        var count = _tasks.Count;

        for (var i = 0; i < count; i++)
        {
            if (_tasks.TryDequeue(out var task))
            {
                TryExecuteTask(task);
                task.GetAwaiter().GetResult();
            }
        }

        return count;
    }

    protected override void QueueTask(Task task)
        => _tasks.Enqueue(task);

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued)
        => ReferenceEquals(task, _inlineTask) && TryExecuteTask(task);

    protected override IEnumerable<Task> GetScheduledTasks()
        => _tasks;
}
