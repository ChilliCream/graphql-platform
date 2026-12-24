using System.Diagnostics;

namespace Foam;

// Runs its source for one listener. It exists only in prepared plans, which never leave the runtime, so it looks
// like its source and no visitor sees it.
internal sealed class ObserveNode<TRoot, TResult> : PlanNode<TRoot, TResult>
{
    internal ObserveNode(PlanNode<TRoot, TResult> source, StepInfo step, StepListener listener, bool runsPlan)
        : base(source.Location)
    {
        Source = source;
        Step = step;
        Listener = listener;
        RunsPlan = runsPlan;
    }

    public override PlanNodeType NodeType => Source.NodeType;

    internal PlanNode<TRoot, TResult> Source { get; }

    internal StepInfo Step { get; }

    internal StepListener Listener { get; }

    // True when the source is the plan of the observed step itself, which checks for cancellation and restores the
    // ambient context as it does unobserved. False when the source is invoked directly: the admitted call, another
    // observation of it, or a StepEntryNode.
    internal bool RunsPlan { get; }

    internal override Type? DiagnosticStepType => Source.DiagnosticStepType;

    internal override bool ComputeIsSynchronous() => Source.IsSynchronous;

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitObserve(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => StepRuntime.ObserveAsync(this, root, scope, context);
}
