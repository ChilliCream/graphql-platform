namespace Foam.Hosting.Tests;

internal sealed class GroupedCatalog;

internal sealed class GroupedArchive;

internal static partial class GroupedStartupSteps
{
    [Step]
    internal sealed partial record ReadCatalog
    {
        private int Execute(GroupedCatalog catalog) => 1;
    }

    [Step]
    internal sealed partial record ReadArchive
    {
        private IStep<int> Execute() => new LoadArchive();
    }

    [Step]
    private sealed partial record LoadArchive
    {
        private int Execute(GroupedArchive archive) => 2;
    }
}
