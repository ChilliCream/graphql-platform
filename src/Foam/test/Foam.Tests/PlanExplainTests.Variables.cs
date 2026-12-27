using Foam.Testing;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

public sealed partial class PlanExplainTests
{
    [Fact]
    public async Task Explain_Should_DistinguishTwoLiveValues_When_DoMovesTheOuterNameEarlier()
    {
        // arrange
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime(log));
        var step = NameMoved(4);

        // act
        var text = NameMoved.Plan.Explain();
        var result = await executor.ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(4, result.Value);
        Assert.Equal<IStep>([step, Compute(4), Hold(5), NoteNumber(5), Hold(4)], log.Calls);
        Assert.Equal(
            """
            NameMoved(int Id)
              returns: int
              can fail with: Busy

              c = Compute
              c2 = Hold (uses c)
                can fail with: Busy
              NoteNumber (uses c2)
              Hold (uses c)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public async Task Explain_Should_KeepBothNamesDistinct_When_AnInnerLambdaShadowsItsParent()
    {
        // arrange
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime(log));
        var step = ShadowThen(4);

        // act
        var text = ShadowThen.Plan.Explain();
        var result = await executor.ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(9, result.Value);
        Assert.Equal<IStep>([step, Compute(4), Compute(5), Hold(5), Compute(9)], log.Calls);
        Assert.Equal(
            """
            ShadowThen(int Id)
              returns: int
              can fail with: Busy

              x = Compute
              x2 = Compute (uses x)
              y = Hold (uses x2)
                can fail with: Busy
              Compute (uses x, y)
            """,
            text);
    }

    [Fact]
    public void Explain_Should_SkipAnAuthoredName_When_NumberingWouldReuseIt()
    {
        // arrange
        var plan = NameReserved.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            NameReserved(int Id)
              returns: int
              can fail with: Busy

              c = Compute
              c3 = Hold (uses c)
                can fail with: Busy
              NoteNumber (uses c3)
              c2 = Compute (uses c)
              Hold (uses c, c2)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ReuseTheUnnumberedName_When_TheEarlierBindingIsOutOfScope()
    {
        // arrange
        var plan = NameReused.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            NameReused(int Id)
              returns: int
              can fail with: Busy

              c = Compute
              c = Compute (uses c)
              Hold (uses c)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public async Task Explain_Should_NotReuseTheBlockName_When_RecoveryCanReplaceTheGroupedResult()
    {
        // arrange
        var plan = RecoverNamedPair.Plan;
        var step = RecoverNamedPair(-1);

        // act
        var text = plan.Explain();
        var result = await new StepExecutor().ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(0, result.Value);
        Assert.Equal(
            """
            RecoverNamedPair(int Id)
              returns: int
              can fail with: Busy

              pair = at the same time
                Compute
                Hold
                  can fail with: Busy
              NoteNumber (uses pair)
              on failure
                one of (uses error)
                  case 1
                    a computed ValueTuple<int, int>
                  case 2
                    fail (uses error)
              Hold (uses the results above)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ReuseTheBlockName_When_DoKeepsTheGroupedResult()
    {
        // arrange
        var plan = UseNamedPair.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            UseNamedPair(int Id)
              returns: int
              can fail with: Busy

              pair = at the same time
                Compute
                Hold
                  can fail with: Busy
              NoteNumber (uses pair)
              Hold (uses pair)
                can fail with: Busy
            """,
            text);
    }
}
