using Foam;

namespace ProjectTracker.Inspection;

[Step]
internal sealed partial record PreviewProject(int Id, bool AllowPlaceholder)
{
    private IStep<Project> Execute()
        => AllowPlaceholder
            ? new FindOrPreview(Id)
            : new FindOrPreview(Id).Then(project => Projects.GetById(project.Id));
}
