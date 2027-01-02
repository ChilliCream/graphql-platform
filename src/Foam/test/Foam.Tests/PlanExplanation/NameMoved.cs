namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record NameMoved(int Id)
{
    private IStep<int> Execute()
        => ValueSteps
            .Compute(Id)
            .Do(v => ValueSteps.Hold(v + 1).Then(c => ValueSteps.NoteNumber(c)))
            .Then(c => ValueSteps.Hold(c));
}
