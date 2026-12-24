using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Foam.Testing;

/// <summary>
/// Records the steps that a runtime calls. Pass it to the runtime of a test:
/// <c>new StepRuntime([log], [replacement])</c>, or <c>new StepRuntime(log)</c> without replacements.
/// </summary>
/// <remarks>
/// The log starts with the step given to the executor. A step that a replacement answers is in the log too, and a
/// retried step is there once for each attempt. Wrappers such as <c>Then</c> and <c>WhenAll</c> are not, but the steps
/// they call are. A log records every run of its runtime.
/// </remarks>
public sealed class CallLog : StepListener, IStepRecorder
{
    private readonly ConcurrentQueue<IStep> _calls = new();

    /// <summary>
    /// Gets a snapshot of the called steps in the order in which they started. A step holds its inputs, so generated
    /// steps with equal inputs are equal.
    /// </summary>
    public ImmutableArray<IStep> Calls => [.. _calls];

    /// <inheritdoc />
    public override bool CanHandle(StepInfo step) => true;

    void IStepRecorder.Record(IStep step) => _calls.Enqueue(step);
}
