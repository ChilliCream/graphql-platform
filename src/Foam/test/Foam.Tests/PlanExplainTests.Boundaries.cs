using Foam.Testing;
namespace Foam.Tests.PlanExplanation;

public sealed partial class PlanExplainTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Explain_Should_ShowWhatCleanupCovers_When_FinallyWrapsOneOrBothCalls(bool all)
    {
        // arrange
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime(log));
        IStep<int> step = all ? new FinallyAll(-1) : new FinallyLast(-1);

        // act
        var text = all ? FinallyAll.Plan.Explain() : FinallyLast.Plan.Explain();
        var result = await executor.ExecuteAsync(step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(typeof(Busy), result.Error.Type);
        Assert.Equal<IStep>(
            all ? [step, ValueSteps.Hold(-1), ValueSteps.Note()] : [step, ValueSteps.Hold(-1)],
            log.Calls);
        Assert.Equal(
            all
                ? """
                FinallyAll(int Id)
                  returns: int
                  can fail with: Busy

                  a = ValueSteps.Hold
                    can fail with: Busy
                  ValueSteps.Hold (uses a)
                    can fail with: Busy
                  at the end, always
                    ValueSteps.Note
                """
                : """
                FinallyLast(int Id)
                  returns: int
                  can fail with: Busy

                  a = ValueSteps.Hold
                    can fail with: Busy
                  group:
                    ValueSteps.Hold (uses a)
                      can fail with: Busy
                    at the end, always
                      ValueSteps.Note
                """,
            text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Explain_Should_ShowWhatRecoveryCovers_When_OrElseWrapsOneOrBothCalls(bool all)
    {
        // arrange
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime(log));
        IStep<int> step = all ? new RecoverAll(-1) : new RecoverLast(-1);

        // act
        var text = all ? RecoverAll.Plan.Explain() : RecoverLast.Plan.Explain();
        var result = await executor.ExecuteAsync(step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            all ? "ok: 0" : "error: Busy",
            result.IsOk ? $"ok: {result.Value}" : $"error: {result.Error.Type.Name}");
        Assert.Equal<IStep>(
            all ? [step, ValueSteps.Hold(-1), ValueSteps.Compute(0)] : [step, ValueSteps.Hold(-1)],
            log.Calls);
        Assert.Equal(
            all
                ? """
                RecoverAll(int Id)
                  returns: int

                  a = ValueSteps.Hold
                    can fail with: Busy
                  ValueSteps.Hold (uses a)
                    can fail with: Busy
                  on failure
                    one of (uses error)
                      case 1
                        ValueSteps.Compute
                      case 2
                        fail (uses error)
                """
                : """
                RecoverLast(int Id)
                  returns: int
                  can fail with: Busy

                  a = ValueSteps.Hold
                    can fail with: Busy
                  group:
                    ValueSteps.Hold (uses a)
                      can fail with: Busy
                    on failure
                      one of (uses error)
                        case 1
                          ValueSteps.Compute
                        case 2
                          fail (uses error)
                """,
            text);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(8)]
    public async Task Explain_Should_PutReleaseBelowTheBody_When_UsingFollowsAnotherCall(int id)
    {
        // arrange
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime(log));
        var step = new UseAfterHold(id);

        // act
        var text = UseAfterHold.Plan.Explain();
        var result = await executor.ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(id > 5, result.IsOk);
        Assert.Equal<IStep>(
            id switch
            {
                < 0 => [step, ValueSteps.Hold(id)],
                < 5 => [step, ValueSteps.Hold(id), ValueSteps.Hold(id - 5)],
                _ => [step, ValueSteps.Hold(id), ValueSteps.Hold(id - 5), ValueSteps.Compute(id - 5), ValueSteps.Note()]
            },
            log.Calls);
        Assert.Equal(
            """
            UseAfterHold(int Id)
              returns: int
              can fail with: Busy

              a = ValueSteps.Hold
                can fail with: Busy
              held = ValueSteps.Hold (uses a)
                can fail with: Busy
              using held
                ValueSteps.Compute (uses held)
                at the end, always
                  ValueSteps.Note
            """,
            text);
    }

    [Fact]
    public void Explain_Should_NotDescribeAnIntermediateTupleAsAReturn_When_AContinuationReadsIt()
    {
        // arrange
        var plan = MapTuple.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            MapTuple(int Id)
              returns: int
              can fail with: Busy

              v = ValueSteps.Compute
              a computed ValueTuple<int, int> (uses v)
              c = ValueSteps.Hold (uses the results above)
                can fail with: Busy
              ValueSteps.Hold (uses c)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public void Explain_Should_NotDescribeAnActionValueAsAReturn_When_DoKeepsItsSource()
    {
        // arrange
        var plan = DoMap.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            DoMap(int Id)
              returns: int
              can fail with: Busy

              c = ValueSteps.Compute
              n = ValueSteps.Hold (uses c)
                can fail with: Busy
              a computed int (uses n)
              ValueSteps.Hold (uses c)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public void Explain_Should_NotDescribeItemValuesAsReturns_When_APlanCollectsThem()
    {
        // arrange
        var plan = ComputeEach.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ComputeEach(int[] Values)
              returns: ImmutableArray<int>

              for each value, in order
                a computed int (uses value)
            """,
            text);
    }

    [Fact]
    public void Explain_Should_NotNameTheDiscard_When_AContinuationIgnoresItsInput()
    {
        // arrange
        var plan = RunDiscard.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            RunDiscard(int Id)
              returns: int
              can fail with: Busy

              ValueSteps.Hold
                can fail with: Busy
              ValueSteps.Compute
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowWhatCancellationCovers_When_ProvideTranslatesIt()
    {
        // arrange
        var plan = RecoverInScope.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            RecoverInScope(int Id, CancellationToken Token)
              returns: int
              can fail with: AccessDenied, Busy

              value = ValueSteps.Hold
                can fail with: Busy
              with CancellationToken in scope
                ValueSteps.Hold (uses value)
                  can fail with: Busy
                on cancellation
                  fail (uses value)
            """,
            text);
    }
}
