using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record FindOrPreview(int Id)
{
    private IStep<Project> Execute()
        => GetProjectById(Id)
            .OrElse(error =>
                error switch
                {
                    ProjectNotFound e => Ok(new Project(e.Id, "Preview", false)),
                    _ => error
                }
            );
}
