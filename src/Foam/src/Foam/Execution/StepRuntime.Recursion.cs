using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

public sealed partial class StepRuntime
{
    internal ValueTask<Result<TResult>> ExecuteRecursiveCallAsync<TRoot, TStep, TResult>(
        RecursiveCallNode<TRoot, TStep, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        where TStep : IStep<TResult>
    {
        EnsureRecursionStack(typeof(TStep), node.Location);
        var plan = node.Plan;
        var callee = node.Create(ref root.Value, scope);
        return Handlers is { } handlers
            ? HandleAsync(
                handlers,
                new StepCall<TResult, TStep>(callee, context) { LinkedPlan = plan },
                PlanCaller<TRoot>.Type,
                node.CallNumber,
                node.RunLocation)
            : ExecuteNodeAsync(plan, callee, default, context);
    }

    /// <summary>
    /// Checks that there is enough stack to enter a recursive composition call.
    /// </summary>
    /// <param name="stepType">The called step's type.</param>
    /// <param name="location">The recursive call's source location, if known.</param>
    /// <exception cref="InvalidOperationException">There is not enough stack for the call.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public void EnsureRecursionStack(Type stepType, SourceLocation? location)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw ThrowHelper.RecursionTooDeep(stepType, location);
        }
    }
}
