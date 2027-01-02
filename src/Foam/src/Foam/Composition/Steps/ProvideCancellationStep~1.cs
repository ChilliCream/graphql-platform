using System.Diagnostics;

namespace Foam;

internal sealed record ProvideCancellationStep<T>(IStep<T> Child, CancellationToken Token, Func<Failure> OnCancellation)
    : IUnobservedStep
    , IStep<T>
{
    public static Plan<ProvideCancellationStep<T>, T> Plan { get; } = CreatePlan();

    IPlan<T> IStep<T>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<T>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<ProvideCancellationStep<T>, T> CreatePlan()
    {
        ScopeFunction<ProvideCancellationStep<T>, Failure> onCancellation = [StackTraceHidden]
        static (ref step, _) => step.OnCancellation();

        return new(
            PlanNode.Provide(
                PlanNode.Ok<ProvideCancellationStep<T>, CancellationToken>(static (ref step, _) => step.Token),
                PlanNode.CallAsync<ProvideCancellationStep<T>, IStep<T>, T>(static (ref step, _) => step.Child),
                onCancellation))
        {
            IsRunByStepEntry = true
        };
    }
}
