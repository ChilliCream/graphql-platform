using System.Diagnostics;

namespace Foam;

internal sealed record ProvideStep<T, TResource>(IStep<T> Child, TResource Resource) : IUnobservedStep, IStep<T>
    where TResource : notnull
{
    public static Plan<ProvideStep<T, TResource>, T> Plan { get; } = CreatePlan();

    IPlan<T> IStep<T>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<T>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ProvideStep<T, TResource>, T> CreatePlan()
        => new(
            PlanNode.Provide(
                PlanNode.Ok<ProvideStep<T, TResource>, TResource>(static (ref step, _) => step.Resource),
                PlanNode.CallAsync<ProvideStep<T, TResource>, IStep<T>, T>(static (ref step, _) => step.Child)))
        {
            IsRunByStepEntry = true
        };
}
