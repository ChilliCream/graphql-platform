using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record UseNamedPair(int Id)
{
    private IStep<int> Execute()
        => WhenAll(ValueSteps.Compute(Id), ValueSteps.Hold(2))
            .Do(pair => ValueSteps.NoteNumber(pair.Item1))
            .Then((a, b) => ValueSteps.Hold(a + b));
}
