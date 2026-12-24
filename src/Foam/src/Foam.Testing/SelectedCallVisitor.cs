using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam.Testing;

internal abstract class SelectedCallVisitor(StepSelector select) : PlanVisitor
{
    internal Plan<TRoot, TResult> Rewrite<TRoot, TResult>(Plan<TRoot, TResult> plan) where TRoot : IStep<TResult>
    {
        var rewritten = plan.Rewrite(this);
        return Found ? rewritten : throw ThrowHelper.NoMatchingCall();
    }

    private bool Found { get; set; }

    protected sealed override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        var stepType = typeof(TStep);
        if (select.Matches(new(node, stepType, node.ParametersRead, node.Contract, node.DeclaredErrors)))
        {
            Found = true;
            return RewriteCall(node);
        }

        if (select.RuntimeType is { IsAbstract: false } runtimeType
            && stepType.IsAssignableFrom(runtimeType))
        {
            Found = true;
            return RewriteOpaqueCall(node, runtimeType);
        }

        return VisitCallPlan(node);
    }

    private PlanNode<TRoot, TResult> RewriteOpaqueCall<TRoot, TStep, TResult>(
        CallNode<TRoot, TStep, TResult> node,
        Type runtimeType)
        where TStep : IStep<TResult>
    {
        var location = node.Location;
        var parameter = PlanNode.Parameter<TStep>("step", location);
        var create = PlanNode.Ok<TRoot, TStep>(Create, location, node.ParametersRead);
        var test =
            PlanNode.Ok<TRoot, bool>(
                (ref _, scope) => scope.Get(parameter)?.GetType() == runtimeType,
                location,
                [parameter]);
        PlanNode<TRoot, TResult> original;
        if (node.Plan is not null)
        {
            original = VisitCallPlan(node).Update(UseCreatedStep, [parameter]);
        }
        else
        {
            original =
                PlanNode.CallAsync<TRoot, TStep, TResult>(
                    UseCreatedStep,
                    [parameter],
                    node.Contract,
                    node.DeclaredErrors,
                    location,
                    node.CallNumber,
                    node.IsSynchronous);
        }

        var matched = RewriteRuntimeMatch(original, runtimeType, node.DeclaredErrors);
        return PlanNode.Then(
            create,
            PlanNode.Lambda(parameter, PlanNode.Conditional(test, matched, original, location)),
            location);

        TStep UseCreatedStep(ref TRoot _, Scope scope) => scope.Get(parameter);

        [StackTraceHidden]
        TStep Create(ref TRoot root, Scope scope) => node.Create(ref root, scope);
    }

    protected CallNode<TRoot, TStep, TResult> VisitCallPlan<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        where TStep : IStep<TResult>
        => (CallNode<TRoot, TStep, TResult>)base.VisitCall(node);

    protected abstract PlanNode<TRoot, TResult> RewriteCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        where TStep : IStep<TResult>;

    protected abstract PlanNode<TRoot, TResult> RewriteRuntimeMatch<TRoot, TResult>(
        PlanNode<TRoot, TResult> original,
        Type runtimeType,
        ImmutableArray<Type> declaredErrors);
}
