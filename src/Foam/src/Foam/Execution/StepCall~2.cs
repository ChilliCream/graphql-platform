using System.Diagnostics;

namespace Foam;

// How a call runs when nothing replaces it. A struct, so that a call without a listener or a replacement allocates
// nothing for it.
[StackTraceHidden]
internal readonly struct StepCall<T, TStep>(TStep step, StepContext context) where TStep : IStep<T>
{
    public TStep Step { get; } = step;

    public StepContext Context { get; } = context;

    // A walked call of a linked plan runs that plan. It can read the variables of its caller.
    public PlanNode<TStep, T>? LinkedPlan { get; init; }

    public Scope Scope { get; init; }

    // A call that arrives with an unknown step, or that a walk makes, runs through the plan of the step.
    public bool RunsPlan { get; init; }

    public bool IsAdmitted { get; init; }

    public bool IsKnownSynchronous { get; init; }

    public ValueTask<Result<T>> RunAsync()
        => LinkedPlan is { } linked ? Context.Runtime.ExecuteNodeAsync(linked, Step, Scope, Context)
        : RunsPlan
            ? Context.Runtime.ExecutePlanAsync<T, TStep>(Step.Plan, Step, Context, IsAdmitted, IsKnownSynchronous)
        : typeof(TStep).IsAbstract ? StepRuntime.RunEntryAsync(Step.Plan, Step, Context) : Step.RunAsync(Context);
}
