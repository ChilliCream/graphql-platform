using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

internal sealed record ParallelForEachUnitStep<TItem>(
    IEnumerable<TItem> Source,
    Func<TItem, IStep<Unit>> Body,
    int MaxDegreeOfParallelism) : IUnobservedStep, IStep<Unit>
{
    public static Plan<ParallelForEachUnitStep<TItem>, Unit> Plan { get; } = CreatePlan();

    IPlan<Unit> IStep<Unit>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<Unit>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ParallelForEachUnitStep<TItem>, Unit> CreatePlan()
    {
        var item = PlanNode.Parameter<TItem>("item");
        var results = PlanNode.Parameter<ImmutableArray<Unit>>("results");
        var loop = PlanNode.ParallelForEach(
            PlanNode.Ok<ParallelForEachUnitStep<TItem>, IEnumerable<TItem>>(static (ref step, _) => step.Source),
            PlanNode.Lambda(
                item,
                PlanNode.CallAsync<ParallelForEachUnitStep<TItem>, IStep<Unit>, Unit>(CreateBody, [item])),
            PlanNode.Ok<ParallelForEachUnitStep<TItem>, int>(static (ref step, _) => step.MaxDegreeOfParallelism),
            collectResults: false);
        return new(
            PlanNode.Map(
                loop,
                PlanNode.Lambda(results, PlanNode.Ok<ParallelForEachUnitStep<TItem>, Unit>(default(Unit)))))
        {
            IsRunByStepEntry = true
        };

        [StackTraceHidden]
        IStep<Unit> CreateBody(ref ParallelForEachUnitStep<TItem> step, Scope scope) => step.Body(scope.Get(item));
    }
}
