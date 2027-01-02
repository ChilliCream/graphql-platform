namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => (
            from project in new GetProjectById(Id)
            where ProjectCalls.CanWrite(project)
            from updated in new Rename(project, Name)
            select updated);
}
