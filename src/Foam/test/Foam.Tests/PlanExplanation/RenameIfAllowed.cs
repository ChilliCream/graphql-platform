using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RenameIfAllowed(int Id, string Name)
{
    private IStep<Project> Execute()
        => (
            from project in GetProjectById(Id)
            from allowed in MayEdit(project)
            where allowed ? Ok() : Error(new AccessDenied(project.Id))
            from updated in Rename(project, Name)
            select updated);
}
