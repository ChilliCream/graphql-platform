using static Projects.Steps;

namespace Projects;

[QueryType]
public static partial class ProjectQueries
{
    public static GetProjectById GetProject([ID<Project>] int id) => GetProjectById(id);
}
