using static Foam.Flow;

namespace Foam.Tests.PlanExplanation.Folders;

[Step]
internal sealed partial record ConfirmFolder([Ensures<Writable>] Project Item)
{
    private static bool IsWritable([Proves<Writable>] Project item) => item.Id >= 0;

    private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Full());
}

internal static partial class Checks
{
    [Step]
    internal sealed partial record ConfirmFolder([Ensures<Writable>] Project Item)
    {
        private static bool IsWritable([Proves<Writable>] Project item) => item.Id >= 0;

        private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Full());
    }
}
