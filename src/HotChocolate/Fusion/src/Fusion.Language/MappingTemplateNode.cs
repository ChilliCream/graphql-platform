using System.Collections.Immutable;
using System.Text;

namespace HotChocolate.Fusion.Language;

/// <summary>
/// A mapping template and its ordered text and expression parts.
/// </summary>
public sealed class MappingTemplateNode
{
    internal MappingTemplateNode(ImmutableArray<object> parts)
    {
        Parts = parts;
    }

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
