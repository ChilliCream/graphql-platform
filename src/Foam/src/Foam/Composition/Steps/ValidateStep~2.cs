using System.Diagnostics;

namespace Foam;

internal sealed record ValidateStep<TFirst, TSecond>(IStep<TFirst> First, IStep<TSecond> Second)
    : IUnobservedStep
    , IStep<(TFirst, TSecond)>
{
    public static Plan<ValidateStep<TFirst, TSecond>, (TFirst, TSecond)> Plan { get; } = CreatePlan();

    IPlan<(TFirst, TSecond)> IStep<(TFirst, TSecond)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond)>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ValidateStep<TFirst, TSecond>, (TFirst, TSecond)> CreatePlan()
        => new(
            PlanNode.Validate([
                CreateBranch<TFirst>(
                    static (ref step, _) => step.First,
                    static (ref values, value) => values.Item1 = value),
                CreateBranch<TSecond>(
                    static (ref step, _) => step.Second,
                    static (ref values, value) => values.Item2 = value)
            ]))
        {
            IsRunByStepEntry = true
        };

    private static ValidateBranch<ValidateStep<TFirst, TSecond>, (TFirst, TSecond)> CreateBranch<T>(
        StepFactory<ValidateStep<TFirst, TSecond>, IStep<T>> create,
        SetValue<(TFirst, TSecond), T> set)
        => PlanNode.ValidateBranch(PlanNode.CallAsync<ValidateStep<TFirst, TSecond>, IStep<T>, T>(create), set);
}
