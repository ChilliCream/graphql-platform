using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

public sealed partial class StepRuntime
{
    /// <summary>
    /// Runs the selected plan version with the supplied request and context.
    /// Execution exceptions are reported through the returned task.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> or <paramref name="request"/> is null.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ValueTask<Result<T>> RunAsync<TRoot, T>(Plan<TRoot, T> plan, TRoot request, StepContext context)
        where TRoot : IStep<T>
        => RunAsync(plan, ref request, context);

    /// <summary>
    /// Runs the selected plan version with a mutable receiver.
    /// Execution exceptions are reported through the returned task.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> or <paramref name="request"/> is null.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ValueTask<Result<T>> RunAsync<TRoot, T>(Plan<TRoot, T> plan, ref TRoot request, StepContext context)
        where TRoot : IStep<T>
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);

        return _preparation is null
            ? ExecuteAsync(plan.Root, request, context.WithRuntime(this))
            : ExecuteBodyAsync(plan.Root, request, context.WithRuntime(this));
    }

    // Not inlined: a runtime without listeners pays only the null test.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private ValueTask<Result<T>> ExecuteBodyAsync<TRoot, T>(PlanNode<TRoot, T> root, TRoot request, StepContext context)
        where TRoot : IStep<T>
    {
        PlanNode<TRoot, T> body;
        try
        {
            body = _preparation!.GetBody(root);
        }
        catch (Exception exception)
        {
            return Faulted<T>(exception);
        }

        return ExecuteAsync(body, request, context);
    }

    // The body of the default IStep<T>.RunAsync.
    [StackTraceHidden]
    internal ValueTask<Result<T>> RunStepPlanAsync<T>(IStep<T> step, StepContext context)
    {
        var plan = step.Plan;
        if (plan is not IExecutablePlan<T> executable)
        {
            return plan.ExecuteAsync(this, step, context);
        }

        // The runtime runs a marked plan through the step's entry, so running it from the default would not end.
        return executable.IsRunByStepEntry
            ? throw ThrowHelper.MissingStepEntry(step.GetType())
            : executable.RunAsync(step, context);
    }
}
