namespace Board;

public sealed class ProjectStore
{
    private static readonly Project[] s_projects = [new(1, "Launch"), new(2, "Archive")];

    public Project? Find(int id) => Array.Find(s_projects, project => project.Id == id);

    public List<Project> GetAll() => [.. s_projects];
}
