using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record GetProject(int Id)
{
    private IStep<Project> Execute() => GetProjectById(Id);
}
