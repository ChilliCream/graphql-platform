using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadAndRelease(int Id)
{
    private IStep<Project> Execute() => GetProjectById(Id).Finally(ReleaseProject(Id));
}
