using Foam;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record FindOrPreview(int Id)
{
    private IStep<Project> Execute()
        => Projects
            .GetById(Id)
            .OrElse(error =>
                error switch
                {
                    ProjectNotFound e => Ok(new Project(e.Id, "Preview", false)),
                    _ => error
                }
            );
}
