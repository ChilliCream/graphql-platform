using static Foam.Flow;

namespace Foam.Tests.PlanExplanation.Folders;

[Step]
internal readonly partial record struct ConfirmFolder([Proves<Writable>] Project Item)
{
    private Result<Unit> Execute() => Item.Id < 0 ? Error(new Full()) : Ok();
}
