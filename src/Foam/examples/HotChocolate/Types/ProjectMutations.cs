using static Projects.Steps;

namespace Projects;

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("renameProject")]
    public static RenameProject Rename([ID<Project>] int id, string name) => RenameProject(id, name);

    [GraphQLName("deleteProject")]
    public static DeleteProject Delete([ID<Project>] int id) => DeleteProject(id);
}
