using static Foam.Flow;

namespace Foam.Tests;

public sealed class OrElseFallbackRewriteTests
{
    [Fact]
    public async Task Rewrite_Should_ReturnTheInjectedFailure_When_TheSourceCancelsBeforeRecovery()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var injected = new RewriteFailure();
        var plan = CreateFallbackPlan().Rewrite(new FailFallback(injected));
        var context = StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, new CancelAndFail(cancellation), context);

        // assert
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Same(injected, result.Error.Value);
        Assert.Equal(typeof(RewriteFailure), result.Error.Type);
    }

    private static Plan<CancelAndFail, int> CreateFallbackPlan()
    {
        // The generated shape of OrElse(step), without needing to suppress FOAM304 in the test project.
        var source = PlanNode.CallAsync<CancelAndFail, CancelAndFail, int>(static (ref request, _) => request);
        var fallback =
            PlanNode.CallAsync<CancelAndFail, Fallback, int>(
                static (ref _, _) => new(),
                declaredErrors: [typeof(RewriteFailure)]);
        var error = PlanNode.Parameter<Failure>("error");
        return new(PlanNode.OrElse(source, PlanNode.Lambda(error, fallback)));
    }

    private sealed class FailFallback(RewriteFailure failure) : PlanVisitor
    {
        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
            => node is CallNode<CancelAndFail, Fallback, int>
                ? PlanNode.Fail<CancelAndFail, int>((ref _, _) => Error(failure))
                : base.VisitCall(node);
    }

    private sealed class RewriteFailure;

    private sealed class SourceFailure;

    private readonly record struct CancelAndFail(CancellationTokenSource Cancellation) : IStep<int>
    {
        private static readonly Plan<CancelAndFail, int> s_plan = new(
            PlanNode.LeafAsync<CancelAndFail, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute(StepContext context)
        {
            Cancellation.Cancel();
            return Error(new SourceFailure());
        }
    }

    private readonly record struct Fallback : IStep<int>
    {
        private static readonly Plan<Fallback, int> s_plan = new(
            PlanNode.LeafAsync<Fallback, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute(StepContext context) => Error(new RewriteFailure());
    }
}
