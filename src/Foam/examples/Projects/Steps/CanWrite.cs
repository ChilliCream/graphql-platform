using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
public readonly partial record struct CanWrite([Proves<Writable>] Project Project)
{
    private Result<Unit> Execute()
        => Project.Writable ? Ok() : Error(new AccessDenied(Project.Id));
}
