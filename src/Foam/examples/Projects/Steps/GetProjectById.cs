using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
public readonly partial record struct GetProjectById(int Id)
{
    private Result<Project> Execute(ProjectStore store)
        => store.Find(Id) is { } project
            ? Ok(project)
            : Error(new ProjectNotFound(Id));
}
