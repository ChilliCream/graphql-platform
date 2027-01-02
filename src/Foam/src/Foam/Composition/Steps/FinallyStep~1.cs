using System.Diagnostics;

namespace Foam;

internal sealed record FinallyStep<TResult>(IStep<TResult> Source, IStep<Unit> Cleanup)
    : IUnobservedStep
    , IStep<TResult>
{
    public static Plan<FinallyStep<TResult>, TResult> Plan { get; } = CreatePlan();

    IPlan<TResult> IStep<TResult>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<TResult>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<FinallyStep<TResult>, TResult> CreatePlan()
        => new(
            PlanNode.Finally(
                PlanNode.CallAsync<FinallyStep<TResult>, IStep<TResult>, TResult>(static (ref step, _) => step.Source),
                PlanNode.CallAsync<FinallyStep<TResult>, IStep<Unit>, Unit>(static (ref step, _) => step.Cleanup)))
        {
            IsRunByStepEntry = true
        };
}
