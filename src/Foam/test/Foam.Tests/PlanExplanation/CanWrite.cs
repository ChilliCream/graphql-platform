using static Foam.Flow;

namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct CanWrite([Proves<Writable>] Project Project)
{
    private Result<Unit> Execute() => Project.Writable ? Ok() : Error(new AccessDenied(Project.Id));
}
