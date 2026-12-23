namespace HotChocolate.Fusion.Language;

/// <summary>
/// A value selection within a mapping template.
/// </summary>
public sealed class TemplateExpressionNode
{
    internal TemplateExpressionNode(Location location, IValueSelectionNode value)
    {
        Location = location;
        Value = value;
    }

    public Location Location { get; }

    public IValueSelectionNode Value { get; }
}
