namespace Foam.Tests.PlanExplanation;

internal sealed class ProjectStore
{
    private readonly Dictionary<int, Project> _projects = [];

    public async ValueTask<Project?> FindAsync(int id)
    {
        await Task.Yield();
        return _projects.GetValueOrDefault(id);
    }

    public Project Save(Project project) => _projects[project.Id] = project;
}
