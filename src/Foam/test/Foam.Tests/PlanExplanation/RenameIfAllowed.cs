using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RenameIfAllowed(int Id, string Name)
{
    private IStep<Project> Execute()
        => (
            from project in new GetProjectById(Id)
            from allowed in ProjectCalls.MayEdit(project)
            where allowed ? Ok() : Error(new AccessDenied(project.Id))
            from updated in new Rename(project, Name)
            select updated);
}
