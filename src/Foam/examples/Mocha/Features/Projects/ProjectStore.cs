namespace Projects;

public sealed class ProjectStore
{
    public Project Current { get; set; } = new("Draft");
}
