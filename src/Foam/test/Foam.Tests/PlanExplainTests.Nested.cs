using Foam.Testing;
namespace Foam.Tests.PlanExplanation;

public sealed partial class PlanExplainTests
{
    [Theory]
    [InlineData(true, -1)]
    [InlineData(false, -1)]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    [InlineData(false, 3)]
    public async Task Explain_Should_PreserveEachBoundary_When_NestedHandlersRunBeforeOrAfterAnotherStep(
        bool before,
        int id)
    {
        // arrange
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime(log));
        var token = TestContext.Current.CancellationToken;
        IStep<int> step = before ? new NestedBefore(id, token) : new NestedAfter(id, token);

        // act
        var text = before ? NestedBefore.Plan.Explain() : NestedAfter.Plan.Explain();
        var result = await executor.ExecuteAsync(step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal<int?>(id == 3 ? 2 : null, result.IsOk ? result.Value : null);
        if (id < 0)
        {
            Assert.Equal<IStep>(
                before
                    ? [step, ValueSteps.Hold(id - 1), ValueSteps.Note("outside cleanup")]
                    : [step, ValueSteps.Hold(id)],
                log.Calls);
        }
        else if (id == 0)
        {
            Assert.Equal<IStep>(
                before
                    ? [step, ValueSteps.Hold(-1), ValueSteps.Note("outside cleanup")]
                    : [step, ValueSteps.Hold(0), ValueSteps.Hold(-1), ValueSteps.Note("outside cleanup")],
                log.Calls);
        }
        else
        {
            Assert.Equal<IStep>(
                before
                    ?
                    [
                        ValueSteps.Note("release"),
                        ValueSteps.Compute(2),
                        ValueSteps.Note("outside cleanup"),
                        ValueSteps.Hold(2)
                    ]
                    : [ValueSteps.Note("release"), ValueSteps.Compute(2), ValueSteps.Note("outside cleanup")],
                log.Calls.Skip(log.Calls.Length - (before ? 4 : 3)));
            Assert.Equal(
                ["branch cleanup", "check", "outside cleanup", "release"],
                log.Calls.OfType<ValueSteps.Note>().Select(note => note.Name).Order(StringComparer.Ordinal));
        }

        var body = """
            pair = using lease
              with CancellationToken in scope
                at the same time
                  group:
                    ValueSteps.Hold (uses lease)
                      can fail with: Busy
                    ValueSteps.Note
                    at the end, always
                      ValueSteps.Note
                  group:
                    ValueSteps.Hold (uses lease)
                      can fail with: Busy
                    on failure
                      one of (uses error)
                        case 1
                          ValueSteps.Compute
                        case 2
                          fail (uses error)
                on cancellation
                  fail (uses lease)
              at the end, always
                ValueSteps.Note
            """;
        if (before)
        {
            Assert.Equal(
                """
                NestedBefore(int Id, CancellationToken Token)
                  returns: int
                  can fail with: AccessDenied, Busy

                  lease = ValueSteps.Hold
                    can fail with: Busy
                """
                    + "\n"
                    + Indent(body, 2)
                    + "\n"
                    + """
                      total = ValueSteps.Compute (uses pair)
                      at the end, always
                        ValueSteps.Note
                      ValueSteps.Hold (uses total)
                        can fail with: Busy
                    """,
                text);
        }
        else
        {
            Assert.Equal(
                """
                NestedAfter(int Id, CancellationToken Token)
                  returns: int
                  can fail with: AccessDenied, Busy

                  a = ValueSteps.Hold
                    can fail with: Busy
                  group:
                    lease = ValueSteps.Hold (uses a)
                      can fail with: Busy
                """
                    + "\n"
                    + Indent(body, 4)
                    + "\n"
                    + """
                        ValueSteps.Compute (uses pair)
                        at the end, always
                          ValueSteps.Note
                    """,
                text);
        }
    }

    [Fact]
    public void Explain_Should_ListWrapperErrorsWithoutRepeatingChildErrors_When_TheChildIsVisible()
    {
        // arrange
        var plan = RetryAndTimeout.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            RetryAndTimeout(int Id)
              returns: int
              can fail with: TimedOut, Busy

              Timeout<int>
                can fail with: TimedOut
                wraps:
                  Retry<int, Busy>
                    wraps:
                      ValueSteps.Hold
                        can fail with: Busy
                steps:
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

    private static string Indent(string text, int depth)
        => string.Join('\n', text.Split('\n').Select(line => new string(' ', depth) + line));
}
