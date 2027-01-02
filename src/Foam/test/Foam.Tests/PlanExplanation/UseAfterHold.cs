using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record UseAfterHold(int Id)
{
    private IStep<int> Execute()
        => ValueSteps
            .Hold(Id)
            .Then(a => Using(ValueSteps.Hold(a - 5), held => ValueSteps.Compute(held), _ => ValueSteps.Note()));
}
