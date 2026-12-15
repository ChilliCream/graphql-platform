namespace HotChocolate.Fusion.Language;

/// <summary>
/// Literal text within a mapping template.
/// </summary>
public sealed class TemplateTextNode
{
    internal TemplateTextNode(Location location, string value)
    {
        Location = location;
        Value = value;
    }

    public Location Location { get; }

    public string Value { get; }
}
