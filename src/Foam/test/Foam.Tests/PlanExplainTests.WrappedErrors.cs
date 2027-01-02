using Foam.Resilience;
namespace Foam.Tests.PlanExplanation;

public sealed partial class PlanExplainTests
{
    [Fact]
    public async Task Explain_Should_ShowChildErrors_When_MapChangesOnlyTheSuccessValue()
    {
        // arrange
        var step = new Plus(ValueSteps.Hold(-1));

        // act
        var text = Plus.Plan.Explain();
        var result = await new StepExecutor().ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(typeof(Busy), result.Error.Type);
        Assert.Equal(
            """
            Plus(IStep<int> Next)
              returns: int
              can fail with: errors of the wrapped step

              v = run the wrapped step
              return a computed int (uses v)
            """,
            text);
    }

    [Fact]
    public async Task Explain_Should_ExcludeHandledErrors_When_RecoveryPassesTheRestThrough()
    {
        // arrange
        var executor = new StepExecutor();
        var token = TestContext.Current.CancellationToken;

        // act
        var text = RescueBusy.Plan.Explain();
        var handled = await executor.ExecuteAsync((IStep<int>)new RescueBusy(ValueSteps.Hold(-1)), token);
        var unhandled = await executor.ExecuteAsync((IStep<int>)new RescueBusy(ValueSteps.Refuse(-1)), token);

        // assert
        Assert.Equal(0, handled.Value);
        Assert.Equal(typeof(Denied), unhandled.Error.Type);
        Assert.Equal(
            """
            RescueBusy(IStep<int> Next)
              returns: int
              can fail with: errors of the wrapped step, except Busy

              run the wrapped step
              on failure
                one of (uses error)
                  case 1
                    return a computed int
                  case 2
                    fail (uses error)
            """,
            text);
    }

    [Fact]
    public async Task Explain_Should_NotShowOriginalChildErrors_When_MapErrorReplacesEveryError()
    {
        // arrange
        var step = new Renamed(ValueSteps.Hold(-1));

        // act
        var text = Renamed.Plan.Explain();
        var result = await new StepExecutor().ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new Denied(8), result.Error.Value);
        Assert.Equal(
            """
            Renamed(IStep<int> Next)
              returns: int
              can fail with: Denied

              run the wrapped step
              on failure
                fail
            """,
            text);
    }

    [Fact]
    public void Explain_Should_QualifyHandledErrorNames_When_TheirShortNamesCollide()
    {
        // arrange
        var plan = RescueFull.Plan;
        const string handled = "Foam.Tests.PlanExplanation.Folders.Full, Foam.Tests.PlanExplanation.Files.Full";

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            $$"""
            RescueFull(IStep<int> Next)
              returns: int
              can fail with: errors of the wrapped step, except {{handled}}

              run the wrapped step
              on failure
                one of (uses error)
                  case 1
                    return a computed int
                  case 2
                    return a computed int
                  case 3
                    fail (uses error)
            """,
            text);
    }

    [Fact]
    public async Task Explain_Should_ShowBothErrorSources_When_TimeoutCanReturnEither()
    {
        // arrange
        var step = new Timeout<int>(ValueSteps.Hold(-1), TimeSpan.FromMinutes(1));

        // act
        var text = Timeout<int>.Plan.Explain();
        var result = await new StepExecutor().ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(typeof(Busy), result.Error.Type);
        Assert.Equal(
            """
            Timeout<int>(IStep<int> Next, TimeSpan Duration)
              returns: int
              can fail with: TimedOut
              can fail with: errors of the wrapped step

              TimeoutBody<int>
                can fail with: TimedOut
                steps:
                  lease = SelectDeadline
                    can use from scope: Deadline, TimeProvider
                  using lease
                    if (uses lease)
                      with CancellationToken in scope
                        deadline = StartDeadline (uses lease)
                        with Deadline in scope
                          with CancellationToken in scope
                            run the wrapped step
                            on cancellation
                              fail (uses deadline)
                    else
                      with CancellationToken in scope
                        run the wrapped step
                    at the end, always
                      DisposeResource<Deadline.Lease> (uses lease)
            """,
            text);
    }
}
