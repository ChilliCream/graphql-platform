using System.Diagnostics;

namespace Foam;

internal sealed record OrElseStep<T>(IStep<T> Source, Func<object, object> Handler, bool PassThrough = true)
    : IUnobservedStep
    , IStep<T>
{
    public static Plan<OrElseStep<T>, T> Plan { get; } = CreatePlan();

    IPlan<T> IStep<T>.Plan => Plan;

    [StackTraceHidden]
    public ValueTask<Result<T>> RunAsync(StepContext context) => context.Runtime.RunAsync(Plan, this, context);

    private static Plan<OrElseStep<T>, T> CreatePlan()
    {
        var error = PlanNode.Parameter<Failure>("error");
        var source = PlanNode.CallAsync<OrElseStep<T>, IStep<T>, T>(static (ref step, _) => step.Source);
        StepFactory<OrElseStep<T>, IStep<T>> handle = [StackTraceHidden]
        (ref step, scope) =>
        {
            var original = scope.Get(error);
            var payload = original.Value;
            var returned = step.Handler(payload);
            if (step.PassThrough && ReferenceEquals(returned, payload))
            {
                return (Result<T>)original;
            }

            return returned switch
            {
                Failure failure => (Result<T>)StepRuntime.PreserveFailure(failure, original),
                IStep<T> fallback => fallback,
                _ => throw ThrowHelper.InvalidOrElseResult(returned?.GetType())
            };
        };
        var fallback = PlanNode.CallAsync<OrElseStep<T>, IStep<T>, T>(handle, [error]);
        return new(PlanNode.OrElse(source, PlanNode.Lambda(error, fallback))) { IsRunByStepEntry = true };
    }
}
