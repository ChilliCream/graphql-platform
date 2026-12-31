using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed partial class CompiledWholeErrorChainTests
{
    [Theory]
    [InlineData(3, false)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(3, true)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task RunAsync_Should_MatchTheWalk_When_RecoveryConsumesAComputedTuple(int mode, bool mapError)
    {
        // arrange
        var denied = new WholeErrorDenied();
        var plan = WholeErrorTupleChain.Plan;
        var step = new WholeErrorTupleChain(mode, mapError, denied);
        var nodes = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var compiled = await StepRuntime.Default.RunAsync(plan, step, default);
        var walked = await StepRuntime.Default.RunAsync(nodes, step, default);

        // assert
        foreach (var result in new[] { compiled, walked })
        {
            if (mode == 3)
            {
                Assert.Equal(17, result.Value);
            }
            else if (mode == 1)
            {
                Assert.Same(denied, result.Error.Value);
                Assert.Equal(typeof(WholeErrorDenied), result.Error.Type);
            }
            else if (mapError)
            {
                Assert.Equal(new WholeErrorGone(6), result.Error.Value);
                Assert.Equal(typeof(WholeErrorGone), result.Error.Type);
            }
            else
            {
                Assert.Equal(0, result.Value);
            }
        }
    }
}

[Step]
public partial record WholeErrorTupleChain(int Mode, bool MapError, WholeErrorDenied Denied)
{
    private IStep<int> Execute()
        => MapError
            ? WholeErrors
                .WholeErrorLoad(Mode, Denied, new(false))
                .Map(x => (A: x, B: x + 1))
                .MapError(error =>
                    error switch
                    {
                        WholeErrorMissing e => new WholeErrorGone(e.Id),
                        _ => error
                    }
                )
                .Map(t => t.A + t.B)
            : WholeErrors
                .WholeErrorLoad(Mode, Denied, new(false))
                .Map(x => (x, x + 1))
                .OrElse(error =>
                    error switch
                    {
                        WholeErrorMissing => Ok((0, 0)),
                        _ => error
                    }
                )
                .Map(t => t.Item1 + t.Item2);
}
