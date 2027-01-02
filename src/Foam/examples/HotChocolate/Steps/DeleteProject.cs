using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record DeleteProject(int Id)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           from removed in Projects.Write.Remove(project)
           select removed;
}
