using static Projects.Steps;

namespace Projects;

[ObjectType<Project>]
public static partial class ProjectNode
{
    [NodeResolver]
    public static GetProjectById GetProject(int id) => GetProjectById(id);

    public static GetProjectTasks GetTasks([Parent] Project project) => GetProjectTasks(project.Id);
}
