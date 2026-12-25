using System.Runtime.CompilerServices;
using static Foam.Flow;

namespace Foam.Tests;

// A handwritten model of generated sites: no delegate or closure at the helper boundary.
internal static class GeneratedExecutionHelpers
{
    public static ValueTask<Result<int>> Using(ValueTask<Result<int>> pending)
        => StepRuntime.Default.RunUsingAsync<UsingSite4, int, int>(new(pending), default);

    public static ValueTask<Result<int>> Using4(ValueTask<Result<int>> pending)
        => StepRuntime.Default.RunUsingAsync<UsingSite1, int, int>(new(pending), default);

    public static ValueTask<Result<int>> Finally4(ValueTask<Result<int>> pending)
        => StepRuntime.Default.RunFinallyAsync<FinallySite1, int>(new(pending), default);

    public static ValueTask<Result<int>> Provide(ValueTask<Result<int>> pending)
        => StepRuntime.Default.RunProvideAsync<ProvideSite, int, int>(new(pending), default);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async ValueTask<Result<int>> BodyAsync(ValueTask<Result<int>> pending, StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        return await pending.ConfigureAwait(false);
    }

    private readonly struct ProvideSite(ValueTask<Result<int>> pending) : IAsyncProvideOperations<int, int>
    {
        public PlanNode? ResourceSite => null;

        public ValueTask<Result<int>> Acquire(StepContext context) => new(Ok(42));

        public ValueTask<Result<int>> Body(StepContext context) => BodyAsync(pending, context);
    }

    private readonly struct FinallySite1(ValueTask<Result<int>> pending) : IAsyncFinallyOperations<int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Body(StepContext context)
            => StepRuntime.Default.RunFinallyAsync<FinallySite2, int>(new(pending), context);

        public ValueTask<Result<Unit>> Cleanup(StepContext context) => new(Ok());
    }

    private readonly struct FinallySite2(ValueTask<Result<int>> pending) : IAsyncFinallyOperations<int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Body(StepContext context)
            => StepRuntime.Default.RunFinallyAsync<FinallySite3, int>(new(pending), context);

        public ValueTask<Result<Unit>> Cleanup(StepContext context) => new(Ok());
    }

    private readonly struct FinallySite3(ValueTask<Result<int>> pending) : IAsyncFinallyOperations<int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Body(StepContext context)
            => StepRuntime.Default.RunFinallyAsync<FinallySite4, int>(new(pending), context);

        public ValueTask<Result<Unit>> Cleanup(StepContext context) => new(Ok());
    }

    private readonly struct FinallySite4(ValueTask<Result<int>> pending) : IAsyncFinallyOperations<int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Body(StepContext context)
            => BodyAsync(pending, context);

        public ValueTask<Result<Unit>> Cleanup(StepContext context) => new(Ok());
    }

    private readonly struct UsingSite1(ValueTask<Result<int>> pending) : IAsyncUsingOperations<int, int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Acquire(StepContext context) => new(Ok(42));

        public ValueTask<Result<int>> Body(int resource, StepContext context)
            => StepRuntime.Default.RunUsingAsync<UsingSite2, int, int>(new(pending), context);

        public ValueTask<Result<Unit>> Release(int resource, StepContext context) => new(Ok());
    }

    private readonly struct UsingSite2(ValueTask<Result<int>> pending) : IAsyncUsingOperations<int, int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Acquire(StepContext context) => new(Ok(42));

        public ValueTask<Result<int>> Body(int resource, StepContext context)
            => StepRuntime.Default.RunUsingAsync<UsingSite3, int, int>(new(pending), context);

        public ValueTask<Result<Unit>> Release(int resource, StepContext context) => new(Ok());
    }

    private readonly struct UsingSite3(ValueTask<Result<int>> pending) : IAsyncUsingOperations<int, int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Acquire(StepContext context) => new(Ok(42));

        public ValueTask<Result<int>> Body(int resource, StepContext context)
            => StepRuntime.Default.RunUsingAsync<UsingSite4, int, int>(new(pending), context);

        public ValueTask<Result<Unit>> Release(int resource, StepContext context) => new(Ok());
    }

    private readonly struct UsingSite4(ValueTask<Result<int>> pending) : IAsyncUsingOperations<int, int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Acquire(StepContext context) => new(Ok(42));

        public ValueTask<Result<int>> Body(int resource, StepContext context)
            => BodyAsync(pending, context);

        public ValueTask<Result<Unit>> Release(int resource, StepContext context) => new(Ok());
    }
}
