using System.Diagnostics;

namespace Foam;

internal sealed record MapStep<TSource, TResult>(IStep<TSource> Source, Func<TSource, TResult> Selector)
    : IUnobservedStep
    , IStep<TResult>
{
    public static Plan<MapStep<TSource, TResult>, TResult> Plan { get; } = CreatePlan();

    IPlan<TResult> IStep<TResult>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<TResult>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<MapStep<TSource, TResult>, TResult> CreatePlan()
    {
        var value = PlanNode.Parameter<TSource>("value");
        ScopeFunction<MapStep<TSource, TResult>, TResult> compute = [StackTraceHidden]
        (ref step, scope) => step.Selector(scope.Get(value));

        return new(
            PlanNode.Map(
                PlanNode.CallAsync<MapStep<TSource, TResult>, IStep<TSource>, TSource>(
                    static (ref step, _) => step.Source),
                PlanNode.Lambda(
                    value,
                    PlanNode.Ok<MapStep<TSource, TResult>, TResult>(compute, parametersRead: [value]))))
        {
            IsRunByStepEntry = true
        };
    }
}
