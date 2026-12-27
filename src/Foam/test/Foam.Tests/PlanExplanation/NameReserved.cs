using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record NameReserved(int Id)
{
    private IStep<int> Execute()
        => Compute(Id).Do(v => Hold(v + 1).Then(c => NoteNumber(c))).Then(c => Compute(c).Then(c2 => Hold(c + c2)));
}
