using System.Diagnostics;

namespace Foam;

internal sealed record ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth>(
    IStep<TFirst> First,
    IStep<TSecond> Second,
    IStep<TThird> Third,
    IStep<TFourth> Fourth,
    IStep<TFifth> Fifth,
    IStep<TSixth> Sixth,
    IStep<TSeventh> Seventh,
    IStep<TEighth> Eighth)
    : IUnobservedStep
    , IStep<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)>
{
    public static Plan<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth>,
        (TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)
    > Plan
    { get; } = CreatePlan();

    IPlan<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)> IStep<(
        TFirst,
        TSecond,
        TThird,
        TFourth,
        TFifth,
        TSixth,
        TSeventh,
        TEighth)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)>> RunAsync(
        StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth>,
        (TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)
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
                    static (ref values, value) => values.Item7 = value),
                CreateBranch<TEighth>(
                    static (ref step, _) => step.Eighth,
                    static (ref values, value) => values.Item8 = value)
            ]))
        {
            IsRunByStepEntry = true
        };

    private static ValidateBranch<
        ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth>,
        (TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth)
    > CreateBranch<T>(
        StepFactory<ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth>, IStep<T>> create,
        SetValue<(TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth), T> set)
        => PlanNode.ValidateBranch(
            PlanNode.CallAsync<
                ValidateStep<TFirst, TSecond, TThird, TFourth, TFifth, TSixth, TSeventh, TEighth>,
                IStep<T>,
                T
            >(create),
            set);
}
