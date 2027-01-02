using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record GetProject(int Id)
{
    private IStep<Project> Execute() => Projects.GetById(Id);
}
