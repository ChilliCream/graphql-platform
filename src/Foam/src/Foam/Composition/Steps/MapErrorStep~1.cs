using System.Diagnostics;

namespace Foam;

internal sealed record MapErrorStep<T>(IStep<T> Source, Func<object, object> Selector) : IUnobservedStep, IStep<T>
{
    public static Plan<MapErrorStep<T>, T> Plan { get; } = CreatePlan();

    IPlan<T> IStep<T>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<T>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<MapErrorStep<T>, T> CreatePlan()
    {
        var error = PlanNode.Parameter<Failure>("error");
        var source = PlanNode.CallAsync<MapErrorStep<T>, IStep<T>, T>(static (ref step, _) => step.Source);
        ScopeFunction<MapErrorStep<T>, Failure> translate = [StackTraceHidden]
        (ref step, scope) =>
        {
            var original = scope.Get(error);
            return StepRuntime.TranslateMappedError(step.Selector(original.Value), original);
        };
        var translation = PlanNode.Fail<MapErrorStep<T>, T>(translate, parametersRead: [error]);
        return new(PlanNode.OrElse(source, PlanNode.Lambda(error, translation))) { IsRunByStepEntry = true };
    }
}
