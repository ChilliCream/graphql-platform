using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public static partial class Projects
{
    private sealed class Writable;

    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute(ProjectStore store)
            => store.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
    }

    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.Writable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
    }
}
