using System.Diagnostics;

namespace Foam;

internal sealed record ValidateStep<TFirst, TSecond, TThird, TFourth>(
    IStep<TFirst> First,
    IStep<TSecond> Second,
    IStep<TThird> Third,
    IStep<TFourth> Fourth) : IUnobservedStep, IStep<(TFirst, TSecond, TThird, TFourth)>
{
    public static Plan<
        ValidateStep<TFirst, TSecond, TThird, TFourth>,
        (TFirst, TSecond, TThird, TFourth)
    > Plan
    { get; } = CreatePlan();

    IPlan<(TFirst, TSecond, TThird, TFourth)> IStep<(TFirst, TSecond, TThird, TFourth)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird, TFourth)>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ValidateStep<TFirst, TSecond, TThird, TFourth>, (TFirst, TSecond, TThird, TFourth)> CreatePlan()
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
                    static (ref values, value) => values.Item3 = value),
                CreateBranch<TFourth>(
                    static (ref step, _) => step.Fourth,
                    static (ref values, value) => values.Item4 = value)
            ]))
        {
            IsRunByStepEntry = true
        };

    private static ValidateBranch<
        ValidateStep<TFirst, TSecond, TThird, TFourth>,
        (TFirst, TSecond, TThird, TFourth)
    > CreateBranch<T>(
        StepFactory<ValidateStep<TFirst, TSecond, TThird, TFourth>, IStep<T>> create,
        SetValue<(TFirst, TSecond, TThird, TFourth), T> set)
        => PlanNode.ValidateBranch(
            PlanNode.CallAsync<ValidateStep<TFirst, TSecond, TThird, TFourth>, IStep<T>, T>(create),
            set);
}
