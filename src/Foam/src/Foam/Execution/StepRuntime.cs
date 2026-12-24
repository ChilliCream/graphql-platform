using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

/// <summary>
/// Executes steps independently of the service scopes that invoke them.
/// </summary>
[StackTraceHidden]
public sealed partial class StepRuntime
{
    private readonly PlanPreparation? _preparation;

    /// <summary>
    /// Creates a runtime for executing steps.
    /// </summary>
    /// <param name="listeners">
    /// The listeners that observe the steps they select, the first one outermost. They are fixed for the
    /// lifetime of the runtime. Without listeners, plans run as they are.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="listeners"/> or one of its entries is null.</exception>
    public StepRuntime(params IEnumerable<StepListener> listeners)
    {
        ArgumentNullException.ThrowIfNull(listeners);
        ImmutableArray<StepListener> registered = [.. listeners];
        foreach (var listener in registered)
        {
            ArgumentNullException.ThrowIfNull(listener, nameof(listeners));
        }

        if (!registered.IsEmpty)
        {
            _preparation = new(registered);
        }
    }

    /// <summary>
    /// The shared runtime for executors created without an explicit runtime.
    /// </summary>
    public static StepRuntime Default { get; } = new();

    /// <summary>
    /// Creates the context that code passes to the plan entries of this runtime.
    /// </summary>
    /// <param name="services">The application services. Steps without injected dependencies need none.</param>
    /// <param name="cancellationToken">The token that cancels the run.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public StepContext CreateContext(IServiceProvider? services = null, CancellationToken cancellationToken = default)
        => new(this, services, cancellationToken);

    /// <summary>
    /// Executes the plan exposed by the step.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public ValueTask<Result<T>> ExecuteAsync<T>(IStep<T> step, StepContext context)
        => ExecuteAsync<T, IStep<T>>(step, context.WithRuntime(this));

    /// <summary>
    /// Executes a known plan with its typed root.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public ValueTask<Result<T>> ExecuteAsync<TRoot, T>(Plan<TRoot, T> plan, TRoot root, StepContext context)
        where TRoot : IStep<T>
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        return RunAsync(plan, root, context.WithRuntime(this));
    }

    // A step that arrives from outside, or from a call whose step type the plan does not know.
    [StackTraceHidden]
    internal ValueTask<Result<T>> ExecuteAsync<T, TStep>(
        TStep step,
        StepContext context,
        bool admitted = false,
        bool isKnownSynchronous = false)
        where TStep : IStep<T>
    {
        if (!admitted)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
        }

        var plan = step.Plan;

        // One null test and no local for the result: a runtime without listeners pays nothing else.
        return _preparation is null
            ? ExecutePlanAsync<T, TStep>(plan, step, context, admitted, isKnownSynchronous)
            : ExecuteEntryAsync<T, TStep>(plan, step, context, admitted);
    }

    [StackTraceHidden]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ValueTask<Result<T>> ExecutePlanAsync<T, TStep>(
        IPlan<T> plan,
        TStep step,
        StepContext context,
        bool admitted,
        bool isKnownSynchronous = false)
        where TStep : IStep<T>
    {
        // The step's own entry runs this plan without the layers of a walk.
        // Kept out of the switch: as an arm of it, a walked chain of steps runs measurably slower.
        if (plan is IExecutablePlan<T> { IsRunByStepEntry: true })
        {
            return isKnownSynchronous ? step.RunAsync(context) : RunEntryAsync(plan, step, context);
        }

        return plan switch
        {
            Plan<TStep, T> typed => admitted
                ? ExecuteAsync(typed.Root, step, context, admitted: true)
                : ExecuteAsync(typed, step, context),
            IExecutablePlan<T> executable when admitted => executable.ExecuteAdmittedAsync(step, context),
            _ => plan.ExecuteAsync(this, step, context)
        };
    }

    // Runs the entry of a step that its caller does not know. The caller expects an async method: what the step throws
    // is in the task, and the AsyncLocal values that the step writes stay in the step.
    [StackTraceHidden]
    internal static ValueTask<Result<T>> RunEntryAsync<T, TStep>(IPlan<T> plan, TStep step, StepContext context)
        where TStep : IStep<T>
        => plan is IExecutablePlan<T> { HasSynchronousEntry: true }
            ? AwaitEntry<T, TStep>(step, context)
            : step.RunAsync(context);

    [StackTraceHidden]
    private static async ValueTask<Result<T>> AwaitEntry<T, TStep>(TStep step, StepContext context)
        where TStep : IStep<T>
        => await step.RunAsync(context).ConfigureAwait(false);
}
