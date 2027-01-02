using System.Diagnostics;

namespace Foam;

internal sealed record ThenStep<TSource, TStep, TResult>(IStep<TSource> Source, Func<TSource, TStep> Next)
    : IUnobservedStep
    , IStep<TResult> where TStep : IStep<TResult>
{
    public static Plan<ThenStep<TSource, TStep, TResult>, TResult> Plan { get; } = CreatePlan();

    IPlan<TResult> IStep<TResult>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<TResult>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ThenStep<TSource, TStep, TResult>, TResult> CreatePlan()
    {
        var value = PlanNode.Parameter<TSource>("value");
        StepFactory<ThenStep<TSource, TStep, TResult>, TStep> createNext = [StackTraceHidden]
        (ref step, scope) => step.Next(scope.Get(value));

        return new(
            PlanNode.Then(
                PlanNode.CallAsync<ThenStep<TSource, TStep, TResult>, IStep<TSource>, TSource>(
                    static (ref step, _) => step.Source),
                PlanNode.Lambda(
                    value,
                    PlanNode.CallAsync<ThenStep<TSource, TStep, TResult>, TStep, TResult>(
                        createNext,
                        parametersRead: [value]))))
        {
            IsRunByStepEntry = true
        };
    }
}
