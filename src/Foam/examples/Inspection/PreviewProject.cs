using Foam;
using static Projects.Steps;

namespace Projects.Inspection;

[Step]
internal sealed partial record PreviewProject(int Id, bool AllowPlaceholder)
{
    private IStep<Project> Execute()
        => AllowPlaceholder
            ? FindOrPreview(Id)
            : FindOrPreview(Id).Then(project => GetProjectById(project.Id));
}
