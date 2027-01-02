namespace Board;

/// <summary>
/// Tells in which service scope a step ran.
/// </summary>
public sealed class Session
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
}
