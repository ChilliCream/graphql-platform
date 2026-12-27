using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record PreviewProject(int Id, bool AllowPlaceholder)
{
    private IStep<Project> Execute()
        => AllowPlaceholder ? FindOrPreview(Id) : FindOrPreview(Id).Then(project => GetProjectById(project.Id));
}
