using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

internal sealed class RecursiveCallNode<TRoot, TStep, TResult> : CallNode<TRoot, TStep, TResult>
    where TStep : IStep<TResult>
{
    private readonly Lazy<PlanNode<TStep, TResult>> _plan;

    internal RecursiveCallNode(
        StepFactory<TRoot, TStep> create,
        Func<PlanNode<TStep, TResult>> plan,
        ImmutableArray<ParameterNode> parametersRead,
        CallContract? contract,
        ImmutableArray<Type> declaredErrors,
        SourceLocation? location) : base(create, parametersRead, contract, declaredErrors, location)
    {
        ArgumentNullException.ThrowIfNull(plan);

        _plan = new(() => plan() ?? throw ThrowHelper.MissingPlan(this));
    }

    internal RecursiveCallNode(
        RecursiveCallNode<TRoot, TStep, TResult> original,
        StepFactory<TRoot, TStep> create,
        ImmutableArray<ParameterNode> parametersRead)
        : base(create, parametersRead, original.Contract, original.DeclaredErrors, original.Location)
    {
        _plan = original._plan;
        ChildArgument = original.ChildArgument;
        ForwardedChildInput = original.ForwardedChildInput;
        CallNumber = original.CallNumber;
    }

    public override PlanNode<TStep, TResult> Plan => _plan.Value;

    internal override bool ComputeIsSynchronous() => false;

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteRecursiveCallAsync(this, root, scope, context);
}
