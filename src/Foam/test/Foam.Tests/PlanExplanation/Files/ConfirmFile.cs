using static Foam.Flow;

namespace Foam.Tests.PlanExplanation.Files;

[Step]
internal readonly partial record struct ConfirmFile([Proves<Writable>] Project Item)
{
    private Result<Unit> Execute() => Item.Id < 0 ? Error(new Full()) : Ok();
}
