using Foam.Testing;
namespace Foam.Tests.PlanExplanation;

public sealed partial class PlanExplainTests
{
    [Fact]
    public async Task Explain_Should_DistinguishTwoLiveValues_When_DoMovesTheOuterNameEarlier()
    {
        // arrange
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime(log));
        var step = new NameMoved(4);

        // act
        var text = NameMoved.Plan.Explain();
        var result = await executor.ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(4, result.Value);
        Assert.Equal<IStep>(
            [step, ValueSteps.Compute(4), ValueSteps.Hold(5), ValueSteps.NoteNumber(5), ValueSteps.Hold(4)],
            log.Calls);
        Assert.Equal(
            """
            NameMoved(int Id)
              returns: int
              can fail with: Busy

              c = ValueSteps.Compute
              c2 = ValueSteps.Hold (uses c)
                can fail with: Busy
              ValueSteps.NoteNumber (uses c2)
              ValueSteps.Hold (uses c)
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
        var step = new ShadowThen(4);

        // act
        var text = ShadowThen.Plan.Explain();
        var result = await executor.ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(9, result.Value);
        Assert.Equal<IStep>(
            [step, ValueSteps.Compute(4), ValueSteps.Compute(5), ValueSteps.Hold(5), ValueSteps.Compute(9)],
            log.Calls);
        Assert.Equal(
            """
            ShadowThen(int Id)
              returns: int
              can fail with: Busy

              x = ValueSteps.Compute
              x2 = ValueSteps.Compute (uses x)
              y = ValueSteps.Hold (uses x2)
                can fail with: Busy
              ValueSteps.Compute (uses x, y)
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

              c = ValueSteps.Compute
              c3 = ValueSteps.Hold (uses c)
                can fail with: Busy
              ValueSteps.NoteNumber (uses c3)
              c2 = ValueSteps.Compute (uses c)
              ValueSteps.Hold (uses c, c2)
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

              c = ValueSteps.Compute
              c = ValueSteps.Compute (uses c)
              ValueSteps.Hold (uses c)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public async Task Explain_Should_NotReuseTheBlockName_When_RecoveryCanReplaceTheGroupedResult()
    {
        // arrange
        var plan = RecoverNamedPair.Plan;
        var step = new RecoverNamedPair(-1);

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
                ValueSteps.Compute
                ValueSteps.Hold
                  can fail with: Busy
              ValueSteps.NoteNumber (uses pair)
              on failure
                one of (uses error)
                  case 1
                    a computed ValueTuple<int, int>
                  case 2
                    fail (uses error)
              ValueSteps.Hold (uses the results above)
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
                ValueSteps.Compute
                ValueSteps.Hold
                  can fail with: Busy
              ValueSteps.NoteNumber (uses pair)
              ValueSteps.Hold (uses pair)
                can fail with: Busy
            """,
            text);
    }
}
