using Foam;

namespace Projects;

[Step]
public readonly partial record struct GetProjectTasks(int ProjectId)
{
    private ProjectTask[] Execute(ProjectStore store) => store.GetTasks(ProjectId);
}
