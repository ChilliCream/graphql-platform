using Foam;

namespace Shop;

internal static class Order
{
    internal static IStep<int> Create() => new __FoamStep_Create();

    private readonly struct __FoamStep_Create : IStep<int>
    {
        private static readonly Plan<__FoamStep_Create, int> s_plan = new(
            PlanNode.LeafAsync<__FoamStep_Create, int>(
                static (ref step, context) => step.RunAsync(context),
                CallContract.Empty,
                []))
        {
            IsRunByStepEntry = true
        };

        public IPlan<int> Plan => s_plan;

        public ValueTask<Result<int>> RunAsync(StepContext context)
            => new(Flow.Ok(context.Get<int, __FoamStep_Create>(null)));
    }
}
