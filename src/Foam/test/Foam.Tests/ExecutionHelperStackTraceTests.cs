using System.Runtime.CompilerServices;

namespace Foam.Tests;

public sealed class ExecutionHelperStackTraceTests
{
    [Theory]
    [InlineData("Finally")]
    [InlineData("Using")]
    [InlineData("Provide")]
    public async Task RunAsync_Should_HideFoamFrames_When_AWrappedStepThrows(string wrapper)
    {
        // arrange
        var root = default(Unit);
        var cleanup = PlanNode.Ok<Unit, Unit>(default(Unit));
        var resource = PlanNode.Ok<Unit, int>(42);
        var parameter = PlanNode.Parameter<int>("resource");
        var body = PlanNode.CallAsync<Unit, ThrowingStep, int>(static (ref Unit _, Scope _) => new());
        var node = wrapper switch
        {
            "Finally" => (PlanNode<Unit, int>)PlanNode.Finally(body, cleanup),
            "Using" => PlanNode.Using(resource, PlanNode.Lambda(parameter, body), PlanNode.Lambda(parameter, cleanup)),
            "Provide" => PlanNode.Provide(resource, body),
            _ => throw new ArgumentOutOfRangeException(nameof(wrapper))
        };

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            var pending = PlanNode.RunAsync(node, root);
            Assert.True(pending.IsCompleted);
            await pending;
        });

        // assert
        var trace = error.StackTrace!;
        Assert.Contains(nameof(ThrowingStep), trace);
        Assert.DoesNotMatch(@"(?m)^\s+at Foam\.(?!Tests\.)", trace);
    }

    private readonly struct ThrowingStep : IStep<int>
    {
        private static readonly Plan<ThrowingStep, int> s_plan = new(
            PlanNode.LeafAsync<ThrowingStep, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Result<int> Execute(StepContext context) => throw new InvalidOperationException();
    }
}
