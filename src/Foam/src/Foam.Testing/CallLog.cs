using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Foam.Testing;

/// <summary>
/// Collects calls from executions of a recording plan.
/// </summary>
public sealed class CallLog
{
    private readonly ConcurrentQueue<CallEntry> _entries = new();

    internal CallLog() { }

    /// <summary>
    /// Gets a snapshot of the calls in the order in which their inputs were recorded.
    /// </summary>
    public ImmutableArray<CallEntry> Calls => ImmutableArray.Create(_entries.ToArray());

    internal void Add<TStep>(TStep step) => _entries.Enqueue(new(step?.GetType() ?? typeof(TStep), step));
}
