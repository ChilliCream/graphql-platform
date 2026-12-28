using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
public sealed partial record CanWrite([Ensures<Writable>] Project Project)
{
    private static bool IsWritable([Proves<Writable>] Project project) => project.Writable;

    private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
}
