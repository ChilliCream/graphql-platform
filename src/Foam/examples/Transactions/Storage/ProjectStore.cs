namespace Transactions;

// A single-user store makes the transaction boundary visible in the console.
internal sealed class ProjectStore : IServiceProvider
{
    private readonly Dictionary<int, Project> _projects = new() { [1] = new(1, "Existing") };

    public bool RejectCommit { get; set; }

    public int BusyAttempts { get; set; }

    public List<string> Trace { get; } = [];

    public Project? Find(int id) => _projects.GetValueOrDefault(id);

    public void Save(Project project) => _projects.Add(project.Id, project);

    public object? GetService(Type serviceType) => serviceType == typeof(ProjectStore) ? this : null;
}
