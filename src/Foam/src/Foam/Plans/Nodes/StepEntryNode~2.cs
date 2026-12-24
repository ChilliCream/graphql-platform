using System.Diagnostics;

namespace Foam;

// The entry of a step as a node that a listener can observe: a plan marked IsRunByStepEntry runs through the step,
// and a plan that is not Foam's runs itself. It exists only in prepared plans and is a leaf to every visitor.
internal sealed class StepEntryNode<TStep, TResult> : PlanNode<TStep, TResult> where TStep : IStep<TResult>
{
    private StepEntryNode() : base(location: null) { }

    public static StepEntryNode<TStep, TResult> Instance { get; } = new();

    public override PlanNodeType NodeType => PlanNodeType.Call;

    internal override bool ComputeIsSynchronous() => false;

    internal override PlanNode Accept(PlanVisitor visitor) => this;

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TStep> root, Scope scope, StepContext context)
        => root.Value.Plan is IExecutablePlan<TResult>
            ? StepRuntime.RunEntryAsync(root.Value.Plan, root.Value, context)
            : root.Value.Plan.ExecuteAsync(context.Runtime, root.Value, context);
}
