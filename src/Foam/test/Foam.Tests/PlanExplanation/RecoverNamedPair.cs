using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RecoverNamedPair(int Id)
{
    private IStep<int> Execute()
        => WhenAll(ValueSteps.Compute(Id), ValueSteps.Hold(Id))
            .Do(pair => ValueSteps.NoteNumber(pair.Item1))
            .OrElse(error =>
                error switch
                {
                    Busy => Ok((0, 0)),
                    _ => error
                }
            )
            .Then((a, b) => ValueSteps.Hold(a + b));
}
