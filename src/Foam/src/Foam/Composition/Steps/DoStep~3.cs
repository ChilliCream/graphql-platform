using System.Diagnostics;

namespace Foam;

internal sealed record DoStep<TSource, TStep, TAction>(IStep<TSource> Source, Func<TSource, TStep> Action)
    : IUnobservedStep
    , IStep<TSource> where TStep : IStep<TAction>
{
    public static Plan<DoStep<TSource, TStep, TAction>, TSource> Plan { get; } = CreatePlan();

    IPlan<TSource> IStep<TSource>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<TSource>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<DoStep<TSource, TStep, TAction>, TSource> CreatePlan()
    {
        var value = PlanNode.Parameter<TSource>("value");
        StepFactory<DoStep<TSource, TStep, TAction>, TStep> createAction = [StackTraceHidden]
        (ref step, scope) => step.Action(scope.Get(value));

        return new(
            PlanNode.Do(
                PlanNode.CallAsync<DoStep<TSource, TStep, TAction>, IStep<TSource>, TSource>(
                    static (ref step, _) => step.Source),
                PlanNode.Lambda(
                    value,
                    PlanNode.CallAsync<DoStep<TSource, TStep, TAction>, TStep, TAction>(
                        createAction,
                        parametersRead: [value]))))
        {
            IsRunByStepEntry = true
        };
    }
}
