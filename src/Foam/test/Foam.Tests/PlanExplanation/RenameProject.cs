using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => (
            from project in GetProjectById(Id)
            where CanWrite(project)
            from updated in Rename(project, Name)
            select updated);
}
