namespace Foam.Tests.PlanExplanation;

internal static partial class ProjectCalls
{
    [Step]
    internal readonly partial record struct Move(
        [Requires<Folders.Writable>] Project Folder,
        [Requires<Files.Writable>] Project File)
    {
        private Project Execute() => File;
    }
}
