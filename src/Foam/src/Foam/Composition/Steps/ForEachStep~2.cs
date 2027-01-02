using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

internal sealed record ForEachStep<TItem, TResult>(IEnumerable<TItem> Source, Func<TItem, IStep<TResult>> Body)
    : IUnobservedStep
    , IStep<ImmutableArray<TResult>>
{
    public static Plan<ForEachStep<TItem, TResult>, ImmutableArray<TResult>> Plan { get; } = CreatePlan();

    IPlan<ImmutableArray<TResult>> IStep<ImmutableArray<TResult>>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<ImmutableArray<TResult>>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ForEachStep<TItem, TResult>, ImmutableArray<TResult>> CreatePlan()
    {
        var item = PlanNode.Parameter<TItem>("item");
        return new(
            PlanNode.ForEach(
                PlanNode.Ok<ForEachStep<TItem, TResult>, IEnumerable<TItem>>(static (ref step, _) => step.Source),
                PlanNode.Lambda(
                    item,
                    PlanNode.CallAsync<ForEachStep<TItem, TResult>, IStep<TResult>, TResult>(CreateBody, [item]))))
        {
            IsRunByStepEntry = true
        };

        [StackTraceHidden]
        IStep<TResult> CreateBody(ref ForEachStep<TItem, TResult> step, Scope scope) => step.Body(scope.Get(item));
    }
}
