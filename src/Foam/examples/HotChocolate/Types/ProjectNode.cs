
namespace ProjectTracker;

[ObjectType<Project>]
public static partial class ProjectNode
{
    [NodeResolver]
    public static Projects.GetById GetProject(int id) => Projects.GetById(id);

    public static Projects.GetTasks GetTasks([Parent] Project project) => Projects.GetTasks(project.Id);
}
