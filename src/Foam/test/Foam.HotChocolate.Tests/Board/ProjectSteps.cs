using Foam;
using static Board.Steps;
using static Foam.Flow;

namespace Board;

[Step]
public readonly partial record struct GetProjectById(int Id)
{
    private Result<Project> Execute(ProjectStore projects)
        => projects.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
}

[Step]
public readonly partial record struct FindProject(int Id)
{
    private Project? Execute(ProjectStore projects) => projects.Find(Id);
}

[Step]
public readonly partial record struct CountTasks(int ProjectId)
{
    private int? Execute() => ProjectId == 1 ? 3 : null;
}

[Step]
public readonly partial record struct GetProjects
{
    private List<Project> Execute(ProjectStore projects) => projects.GetAll();
}

[Step]
public sealed partial record FindProjects(int[] Ids)
{
    private List<Project?> Execute(ProjectStore projects) => [.. Ids.Select(projects.Find)];
}

[Step]
public readonly partial record struct GetProjectGrid
{
    private Project?[][]? Execute(ProjectStore projects) => [[projects.Find(1), null], []];
}

[Step]
public readonly partial record struct GetProjectId(string Name)
{
    private int Execute() => Name.Length;
}

[Step]
public readonly partial record struct AddSuffix(Project Project, string Suffix)
{
    private Project Execute() => Project with { Name = Project.Name + Suffix };
}

[Step]
public sealed partial record GetMarkedProject(int Id)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           from marked in AddSuffix(project, "!")
           select marked;
}

[Step]
public readonly partial record struct WaitForProject(int Id)
{
    private async Task<Project> Execute(ProjectStore projects, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken);
        return projects.Find(Id)!;
    }
}

[Step]
public readonly partial record struct GetSessionId
{
    private string Execute(Session session) => session.Id;
}
