using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record ProjectTitle(int Id)
{
    private IStep<string> Execute()
        => from project in GetProjectById(Id)
           let title = project.Name.Trim()
           select title;
}
