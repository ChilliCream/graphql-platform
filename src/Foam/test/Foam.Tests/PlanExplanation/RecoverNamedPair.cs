using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RecoverNamedPair(int Id)
{
    private IStep<int> Execute()
        => WhenAll(Compute(Id), Hold(Id))
            .Do(pair => NoteNumber(pair.Item1))
            .OrElse(error =>
                error switch
                {
                    Busy => Ok((0, 0)),
                    _ => error
                }
            )
            .Then((a, b) => Hold(a + b));
}
