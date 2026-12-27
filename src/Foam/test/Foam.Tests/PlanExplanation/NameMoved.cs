using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record NameMoved(int Id)
{
    private IStep<int> Execute() => Compute(Id).Do(v => Hold(v + 1).Then(c => NoteNumber(c))).Then(c => Hold(c));
}
