namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record PreviewProject(int Id, bool AllowPlaceholder)
{
    private IStep<Project> Execute()
        => AllowPlaceholder
            ? ProjectCalls.FindOrPreview(Id)
            : ProjectCalls.FindOrPreview(Id).Then(project => new GetProjectById(project.Id));
}
