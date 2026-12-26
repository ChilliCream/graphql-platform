using System.Diagnostics;

namespace Foam;

internal sealed record ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth>(
    IStep<TFirst> First,
    IStep<TSecond> Second,
    IStep<TThird> Third,
    IStep<TFourth> Fourth,
    IStep<TFifth> Fifth) : IUnobservedStep, IStep<(TFirst, TSecond, TThird, TFourth, TFifth)>
{
    public static Plan<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth>,
        (TFirst, TSecond, TThird, TFourth, TFifth)
    > Plan
    { get; } = CreatePlan();

    IPlan<(TFirst, TSecond, TThird, TFourth, TFifth)> IStep<(TFirst, TSecond, TThird, TFourth, TFifth)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird, TFourth, TFifth)>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth>,
        (TFirst, TSecond, TThird, TFourth, TFifth)
    > CreatePlan()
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
                    static (ref values, value) => values.Item4 = value),
                CreateBranch<TFifth>(
                    static (ref step, _) => step.Fifth,
                    static (ref values, value) => values.Item5 = value)
            ]))
        {
            IsRunByStepEntry = true
        };

    private static ValidateBranch<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth>,
        (TFirst, TSecond, TThird, TFourth, TFifth)
    > CreateBranch<T>(
        StepFactory<ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth>, IStep<T>> create,
        SetValue<(TFirst, TSecond, TThird, TFourth, TFifth), T> set)
        => PlanNode.ValidateBranch(
            PlanNode.CallAsync<ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth>, IStep<T>, T>(create),
            set);
}
