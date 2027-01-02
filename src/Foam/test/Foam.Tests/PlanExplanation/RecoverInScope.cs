using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RecoverInScope(int Id, CancellationToken Token)
{
    private IStep<int> Execute()
        => ValueSteps
            .Hold(Id)
            .Then(value => Provide(ValueSteps.Hold(value), Token, () => Error(new AccessDenied(value))));
}
