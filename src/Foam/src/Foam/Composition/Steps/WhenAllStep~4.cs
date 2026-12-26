using System.Diagnostics;

namespace Foam;

internal sealed record WhenAllStep<TFirst, TSecond, TThird, TFourth>(
    IStep<TFirst> First,
    IStep<TSecond> Second,
    IStep<TThird> Third,
    IStep<TFourth> Fourth) : IUnobservedStep, IStep<(TFirst, TSecond, TThird, TFourth)>
{
    public static Plan<
        WhenAllStep<TFirst, TSecond, TThird, TFourth>,
        (TFirst, TSecond, TThird, TFourth)
    > Plan
    { get; } = CreatePlan();

    IPlan<(TFirst, TSecond, TThird, TFourth)> IStep<(TFirst, TSecond, TThird, TFourth)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird, TFourth)>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<WhenAllStep<TFirst, TSecond, TThird, TFourth>, (TFirst, TSecond, TThird, TFourth)> CreatePlan()
        => new(
            PlanNode.WhenAll(
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond, TThird, TFourth>, IStep<TFirst>, TFirst>(
                    static (ref step, _) => step.First),
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond, TThird, TFourth>, IStep<TSecond>, TSecond>(
                    static (ref step, _) => step.Second),
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond, TThird, TFourth>, IStep<TThird>, TThird>(
                    static (ref step, _) => step.Third),
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond, TThird, TFourth>, IStep<TFourth>, TFourth>(
                    static (ref step, _) => step.Fourth)))
        {
            IsRunByStepEntry = true
        };
}
