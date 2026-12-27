using Foam.Testing;
using static Foam.Tests.PlanExplanation.Steps;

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
        IStep<int> step = before ? NestedBefore(id, token) : NestedAfter(id, token);

        // act
        var text = before ? NestedBefore.Plan.Explain() : NestedAfter.Plan.Explain();
        var result = await executor.ExecuteAsync(step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal<int?>(id == 3 ? 2 : null, result.IsOk ? result.Value : null);
        if (id < 0)
        {
            Assert.Equal<IStep>(before ? [step, Hold(id - 1), Note("outside cleanup")] : [step, Hold(id)], log.Calls);
        }
        else if (id == 0)
        {
            Assert.Equal<IStep>(
                before ? [step, Hold(-1), Note("outside cleanup")] : [step, Hold(0), Hold(-1), Note("outside cleanup")],
                log.Calls);
        }
        else
        {
            Assert.Equal<IStep>(
                before
                    ? [Note("release"), Compute(2), Note("outside cleanup"), Hold(2)]
                    : [Note("release"), Compute(2), Note("outside cleanup")],
                log.Calls.Skip(log.Calls.Length - (before ? 4 : 3)));
            Assert.Equal(
                ["branch cleanup", "check", "outside cleanup", "release"],
                log.Calls.OfType<Note>().Select(note => note.Name).Order(StringComparer.Ordinal));
        }

        var body = """
            pair = using lease
              with CancellationToken in scope
                at the same time
                  group:
                    Hold (uses lease)
                      can fail with: Busy
                    Note
                    at the end, always
                      Note
                  group:
                    Hold (uses lease)
                      can fail with: Busy
                    on failure
                      one of (uses error)
                        case 1
                          Compute
                        case 2
                          fail (uses error)
                on cancellation
                  fail (uses lease)
              at the end, always
                Note
            """;
        if (before)
        {
            Assert.Equal(
                """
                NestedBefore(int Id, CancellationToken Token)
                  returns: int
                  can fail with: AccessDenied, Busy

                  lease = Hold
                    can fail with: Busy
                """
                    + "\n"
                    + Indent(body, 2)
                    + "\n"
                    + """
                      total = Compute (uses pair)
                      at the end, always
                        Note
                      Hold (uses total)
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

                  a = Hold
                    can fail with: Busy
                  group:
                    lease = Hold (uses a)
                      can fail with: Busy
                """
                    + "\n"
                    + Indent(body, 4)
                    + "\n"
                    + """
                        Compute (uses pair)
                        at the end, always
                          Note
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
                      Hold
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
