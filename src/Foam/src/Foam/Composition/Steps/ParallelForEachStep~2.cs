using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

internal sealed record ParallelForEachStep<TItem, TResult>(
    IEnumerable<TItem> Source,
    Func<TItem, IStep<TResult>> Body,
    int MaxDegreeOfParallelism) : IUnobservedStep, IStep<ImmutableArray<TResult>>
{
    public static Plan<ParallelForEachStep<TItem, TResult>, ImmutableArray<TResult>> Plan { get; } = CreatePlan();

    IPlan<ImmutableArray<TResult>> IStep<ImmutableArray<TResult>>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<ImmutableArray<TResult>>> RunAsync(StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ParallelForEachStep<TItem, TResult>, ImmutableArray<TResult>> CreatePlan()
    {
        var item = PlanNode.Parameter<TItem>("item");
        return new(
            PlanNode.ParallelForEach(
                PlanNode.Ok<ParallelForEachStep<TItem, TResult>, IEnumerable<TItem>>(
                    static (ref step, _) => step.Source),
                PlanNode.Lambda(
                    item,
                    PlanNode.CallAsync<ParallelForEachStep<TItem, TResult>, IStep<TResult>, TResult>(
                        CreateBody,
                        [item])),
                PlanNode.Ok<ParallelForEachStep<TItem, TResult>, int>(
                    static (ref step, _) => step.MaxDegreeOfParallelism)))
        {
            IsRunByStepEntry = true
        };

        [StackTraceHidden]
        IStep<TResult> CreateBody(ref ParallelForEachStep<TItem, TResult> step, Scope scope)
            => step.Body(scope.Get(item));
    }
}
