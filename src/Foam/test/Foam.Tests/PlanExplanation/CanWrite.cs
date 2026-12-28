using static Foam.Flow;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record CanWrite([Ensures<Writable>] Project Project)
{
    private static bool IsWritable([Proves<Writable>] Project project) => project.Writable;

    private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
}
