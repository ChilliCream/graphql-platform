using System.Diagnostics;

namespace Foam;

internal sealed record WhenAllStep<TFirst, TSecond>(IStep<TFirst> First, IStep<TSecond> Second)
    : IUnobservedStep
    , IStep<(TFirst, TSecond)>
{
    public static Plan<WhenAllStep<TFirst, TSecond>, (TFirst, TSecond)> Plan { get; } = CreatePlan();

    IPlan<(TFirst, TSecond)> IStep<(TFirst, TSecond)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond)>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<WhenAllStep<TFirst, TSecond>, (TFirst, TSecond)> CreatePlan()
        => new(
            PlanNode.WhenAll(
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond>, IStep<TFirst>, TFirst>(
                    static (ref step, _) => step.First),
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond>, IStep<TSecond>, TSecond>(
                    static (ref step, _) => step.Second)))
        {
            IsRunByStepEntry = true
        };
}
