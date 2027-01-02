using System.Collections.Concurrent;

namespace ProjectTracker;

public sealed class ProjectStore
{
    private readonly ConcurrentDictionary<int, Project> _projects = new()
    {
        [1] = new(1, "Draft", true),
        [2] = new(2, "Locked", false)
    };

    private readonly Dictionary<int, ProjectTask[]> _tasks = new()
    {
        [1] = [new("Write the plan", true), new("Book the room", false)],
        [2] = [new("Collect feedback", false)]
    };

    public Project? Find(int id) => _projects.GetValueOrDefault(id);

    public ProjectTask[] GetTasks(int projectId) => _tasks.GetValueOrDefault(projectId, []);

    public void Save(Project project) => _projects[project.Id] = project;

    public void Remove(Project project) => _projects.TryRemove(project.Id, out _);
}
