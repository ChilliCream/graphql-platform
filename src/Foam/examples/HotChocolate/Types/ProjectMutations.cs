
namespace ProjectTracker;

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("renameProject")]
    public static RenameProject Rename([ID<Project>] int id, string name) => new RenameProject(id, name);

    [GraphQLName("deleteProject")]
    public static DeleteProject Delete([ID<Project>] int id) => new DeleteProject(id);
}
