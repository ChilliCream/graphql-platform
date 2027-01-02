namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadAndRelease(int Id)
{
    private IStep<Project> Execute() => new GetProjectById(Id).Finally(ProjectCalls.ReleaseProject(Id));
}
