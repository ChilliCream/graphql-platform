using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record ProjectTitle(int Id)
{
    private IStep<string> Execute()
        => from project in Projects.GetById(Id)
           let title = project.Name.Trim()
           select title;
}
