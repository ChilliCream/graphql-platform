using System.Collections.Immutable;
using System.Text;

namespace HotChocolate.Fusion.Language;

/// <summary>A mapping template and its ordered text and expression parts.</summary>
public sealed class MappingTemplateNode
{
    internal MappingTemplateNode(Location location, ImmutableArray<object> parts)
    {
        Location = location;
        Parts = parts;
    }

    public Location Location { get; }

    public ImmutableArray<object> Parts { get; }

    public override string ToString()
    {
        var builder = new StringBuilder();
        foreach (var part in Parts)
        {
            if (part is TemplateTextNode text)
            {
                builder.Append(text.Value);
            }
            else if (part is TemplateExpressionNode expression)
            {
                builder.Append('{').Append(expression.Value.Print(indented: false)).Append('}');
            }
        }

        return builder.ToString();
    }
}

/// <summary>Literal text within a mapping template.</summary>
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

/// <summary>A value selection within a mapping template.</summary>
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
