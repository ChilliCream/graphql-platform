namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadWritableProject(int Id)
{
    private IStep<Project> Execute()
        => (from project in ProjectCalls.LoadForWrite(Id) where ProjectCalls.CanWrite(project) select project);
}
