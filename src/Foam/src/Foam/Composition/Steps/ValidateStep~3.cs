using System.Diagnostics;

namespace Foam;

internal sealed record ValidateStep<TFirst, TSecond, TThird>(
    IStep<TFirst> First,
    IStep<TSecond> Second,
    IStep<TThird> Third) : IUnobservedStep, IStep<(TFirst, TSecond, TThird)>
{
    public static Plan<ValidateStep<TFirst, TSecond, TThird>, (TFirst, TSecond, TThird)> Plan { get; } = CreatePlan();

    IPlan<(TFirst, TSecond, TThird)> IStep<(TFirst, TSecond, TThird)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird)>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ValidateStep<TFirst, TSecond, TThird>, (TFirst, TSecond, TThird)> CreatePlan()
        => new(
            PlanNode.Validate([
                CreateBranch<TFirst>(
                    static (ref step, _) => step.First,
                    static (ref values, value) => values.Item1 = value),
                CreateBranch<TSecond>(
                    static (ref step, _) => step.Second,
                    static (ref values, value) => values.Item2 = value),
                CreateBranch<TThird>(
                    static (ref step, _) => step.Third,
                    static (ref values, value) => values.Item3 = value)
            ]))
        {
            IsRunByStepEntry = true
        };

    private static ValidateBranch<ValidateStep<TFirst, TSecond, TThird>, (TFirst, TSecond, TThird)> CreateBranch<T>(
        StepFactory<ValidateStep<TFirst, TSecond, TThird>, IStep<T>> create,
        SetValue<(TFirst, TSecond, TThird), T> set)
        => PlanNode.ValidateBranch(PlanNode.CallAsync<ValidateStep<TFirst, TSecond, TThird>, IStep<T>, T>(create), set);
}
