using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record UseNamedPair(int Id)
{
    private IStep<int> Execute()
        => WhenAll(Compute(Id), Hold(2)).Do(pair => NoteNumber(pair.Item1)).Then((a, b) => Hold(a + b));
}
