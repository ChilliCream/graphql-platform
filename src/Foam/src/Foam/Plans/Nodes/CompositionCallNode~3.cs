using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

internal sealed class CompositionCallNode<TRoot, TStep, TResult> : CallNode<TRoot, TStep, TResult>
    where TStep : IStep<TResult>
{
    private readonly Lazy<PlanNode<TStep, TResult>>? _sharedPlan;
    private readonly PlanNode<TStep, TResult>? _rewrittenPlan;

    internal CompositionCallNode(
        StepFactory<TRoot, TStep> create,
        Func<PlanNode<TStep, TResult>> plan,
        ImmutableArray<ParameterNode> parametersRead,
        CallContract? contract,
        ImmutableArray<Type> declaredErrors,
        SourceLocation? location) : base(create, parametersRead, contract, declaredErrors, location)
    {
        ArgumentNullException.ThrowIfNull(plan);

        _sharedPlan = new(() => plan() ?? throw ThrowHelper.MissingPlan(this));
    }

    internal CompositionCallNode(
        StepFactory<TRoot, TStep> create,
        PlanNode<TStep, TResult> plan,
        ImmutableArray<ParameterNode> parametersRead,
        CallContract? contract,
        ImmutableArray<Type> declaredErrors,
        SourceLocation? location) : base(create, parametersRead, contract, declaredErrors, location)
        => _rewrittenPlan = plan;

    internal CompositionCallNode(
        CompositionCallNode<TRoot, TStep, TResult> original,
        StepFactory<TRoot, TStep> create,
        ImmutableArray<ParameterNode> parametersRead)
        : base(create, parametersRead, original.Contract, original.DeclaredErrors, original.Location)
    {
        _sharedPlan = original._sharedPlan;
        _rewrittenPlan = original._rewrittenPlan;
        CallNumber = original.CallNumber;
    }

    internal bool HasSharedPlan => _sharedPlan is not null;

    internal PlanNode<TStep, TResult>? RewrittenPlan => _rewrittenPlan;

    public override PlanNode<TStep, TResult> Plan => _rewrittenPlan ?? _sharedPlan!.Value;

    internal Scope CalleeScope(Scope caller) => _rewrittenPlan is not null ? caller : default;

    internal override bool ComputeIsSynchronous() => IsLinkedPlanSynchronous(Plan);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteCompositionAsync(this, root, scope, context);
}
