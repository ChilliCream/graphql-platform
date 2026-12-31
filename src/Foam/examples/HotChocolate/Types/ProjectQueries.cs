
namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetById GetProject([ID<Project>] int id) => Projects.GetById(id);
}
