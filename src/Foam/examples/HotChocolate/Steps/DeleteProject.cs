using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record DeleteProject(int Id)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project)
           from removed in Remove(project)
           select removed;
}
