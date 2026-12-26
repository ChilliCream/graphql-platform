using System.Diagnostics;

namespace Foam;

internal sealed record ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh>(
    IStep<TFirst> First,
    IStep<TSecond> Second,
    IStep<TThird> Third,
    IStep<TFourth> Fourth,
    IStep<TFifth> Fifth,
    IStep<TSixth> Sixth,
    IStep<TSeventh> Seventh) : IUnobservedStep, IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)>
{
    public static Plan<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh>,
        (TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)
    > Plan
    { get; } = CreatePlan();

    IPlan<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)> IStep<(
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TSixth,
        TSeventh)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh>,
        (TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)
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
                    static (ref values, value) => values.Item5 = value),
                CreateBranch<TSixth>(
                    static (ref step, _) => step.Sixth,
                    static (ref values, value) => values.Item6 = value),
                CreateBranch<TSeventh>(
                    static (ref step, _) => step.Seventh,
                    static (ref values, value) => values.Item7 = value)
            ]))
        {
            IsRunByStepEntry = true
        };

    private static ValidateBranch<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh>,
        (TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh)
    > CreateBranch<T>(
        StepFactory<ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh>, IStep<T>> create,
        SetValue<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh), T> set)
        => PlanNode.ValidateBranch(
            PlanNode.CallAsync<ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh>, IStep<T>, T>(
                create),
            set);
}
