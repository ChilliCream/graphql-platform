using System.Diagnostics;

namespace Foam;

internal sealed record WhenAllStep<TFirst, TSecond, TThird>(
    IStep<TFirst> First,
    IStep<TSecond> Second,
    IStep<TThird> Third) : IUnobservedStep, IStep<(TFirst, TSecond, TThird)>
{
    public static Plan<WhenAllStep<TFirst, TSecond, TThird>, (TFirst, TSecond, TThird)> Plan { get; } = CreatePlan();

    IPlan<(TFirst, TSecond, TThird)> IStep<(TFirst, TSecond, TThird)>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird)>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<WhenAllStep<TFirst, TSecond, TThird>, (TFirst, TSecond, TThird)> CreatePlan()
        => new(
            PlanNode.WhenAll(
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond, TThird>, IStep<TFirst>, TFirst>(
                    static (ref step, _) => step.First),
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond, TThird>, IStep<TSecond>, TSecond>(
                    static (ref step, _) => step.Second),
                PlanNode.CallAsync<WhenAllStep<TFirst, TSecond, TThird>, IStep<TThird>, TThird>(
                    static (ref step, _) => step.Third)))
        {
            IsRunByStepEntry = true
        };
}
