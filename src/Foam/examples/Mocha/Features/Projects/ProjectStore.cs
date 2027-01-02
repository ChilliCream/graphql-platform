namespace ProjectMessaging;

public sealed class ProjectStore
{
    public Project Current { get; set; } = new("Draft");
}
