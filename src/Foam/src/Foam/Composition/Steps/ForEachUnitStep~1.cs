using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

internal sealed record ForEachUnitStep<TItem>(IEnumerable<TItem> Source, Func<TItem, IStep<Unit>> Body)
    : IUnobservedStep
    , IStep<Unit>
{
    public static Plan<ForEachUnitStep<TItem>, Unit> Plan { get; } = CreatePlan();

    IPlan<Unit> IStep<Unit>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<Unit>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ForEachUnitStep<TItem>, Unit> CreatePlan()
    {
        var item = PlanNode.Parameter<TItem>("item");
        var results = PlanNode.Parameter<ImmutableArray<Unit>>("results");
        var loop = new ForEachNode<ForEachUnitStep<TItem>, TItem, Unit>(
            PlanNode.Ok<ForEachUnitStep<TItem>, IEnumerable<TItem>>(static (ref step, _) => step.Source),
            PlanNode.Lambda(item, PlanNode.CallAsync<ForEachUnitStep<TItem>, IStep<Unit>, Unit>(CreateBody, [item])),
            location: null,
            collectResults: false);
        return new(
            PlanNode.Map(loop, PlanNode.Lambda(results, PlanNode.Ok<ForEachUnitStep<TItem>, Unit>(default(Unit)))))
        {
            IsRunByStepEntry = true
        };

        [StackTraceHidden]
        IStep<Unit> CreateBody(ref ForEachUnitStep<TItem> step, Scope scope) => step.Body(scope.Get(item));
    }
}
