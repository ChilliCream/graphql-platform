namespace ProjectTracker;

public sealed class ProjectStore : IServiceProvider
{
    private readonly Dictionary<int, Project> _projects = new()
    {
        [1] = new(1, "Draft", true),
        [2] = new(2, "Locked", false)
    };

    public Project? Find(int id) => _projects.GetValueOrDefault(id);

    public void Save(Project project) => _projects[project.Id] = project;

    public object? GetService(Type serviceType) => serviceType == typeof(ProjectStore) ? this : null;
}
