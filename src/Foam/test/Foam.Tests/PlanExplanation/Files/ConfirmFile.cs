using static Foam.Flow;

namespace Foam.Tests.PlanExplanation.Files;

[Step]
internal sealed partial record ConfirmFile([Ensures<Writable>] Project Item)
{
    private static bool IsWritable([Proves<Writable>] Project item) => item.Id >= 0;

    private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Full());
}

internal static partial class Checks
{
    [Step]
    internal sealed partial record ConfirmFile([Ensures<Writable>] Project Item)
    {
        private static bool IsWritable([Proves<Writable>] Project item) => item.Id >= 0;

        private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Full());
    }
}
