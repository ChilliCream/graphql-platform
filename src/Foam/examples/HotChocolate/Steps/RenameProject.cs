using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           from updated in Projects.Write.Rename(project, Name)
           select updated;
}
