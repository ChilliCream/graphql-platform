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
    /// <summary>
    /// Creates a runtime for executing steps.
    /// </summary>
    /// <param name="listeners">
    /// The listeners that observe the steps they select, the first one outermost. They are fixed for the
    /// lifetime of the runtime.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="listeners"/> or one of its entries is null.</exception>
    public StepRuntime(params IEnumerable<StepListener> listeners) : this(listeners, []) { }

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
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        var bound = context.WithRuntime(this);
        return Handlers is { } handlers
            ? HandleAsync(
                handlers,
                new StepCall<T, IStep<T>>(step, bound) { RunsPlan = true, IsAdmitted = true },
                caller: null,
                number: 0,
                location: null,
                runsOriginal: true)
            : ExecutePlanAsync<T, IStep<T>>(step.Plan, step, bound, admitted: false);
    }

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

    [StackTraceHidden]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask<Result<T>> ExecutePlanAsync<T, TStep>(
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
