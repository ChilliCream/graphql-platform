using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RecoverInScope(int Id, CancellationToken Token)
{
    private IStep<int> Execute()
        => Hold(Id).Then(value => Provide(Hold(value), Token, () => Error(new AccessDenied(value))));
}
