using System.Text;
using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// Converts Apollo request templates to native mapping templates.
/// </summary>
internal static class ApolloTemplateConverter
{
    public static string ConvertRoute(
        string text,
        ConnectVersion version,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings)
        => Convert(text, version, bindings, route: true);

    public static string ConvertValue(
        string text,
        ConnectVersion version,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings)
        => Convert(text, version, bindings, route: false);

    private static string Convert(
        string text,
        ConnectVersion version,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        bool route)
    {
        var parts = ApolloTemplateParser.Parse(text, version);
        var result = new StringBuilder();
        foreach (var part in parts)
        {
            if (part is ApolloTemplateLiteral literal)
            {
                result.Append(literal.Text);
            }
            else if (part is ApolloTemplateExpression expression)
            {
                result.Append('{');
                try
                {
                    result.Append(ApolloMappingConverter.ConvertTemplateExpression(
                        expression.Mapping, bindings, expression.Text));
                }
                catch (ApolloMappingSyntaxException ex)
                {
                    // The expression starts after its opening brace.
                    throw ThrowHelper.InvalidTemplateExpression(
                        new ApolloMappingReader(text),
                        expression.Start + 1 + ex.Position,
                        ex.Message);
                }

                result.Append('}');
            }
        }

        if (route && !parts.Any(p => p is ApolloTemplateExpression))
        {
            result.Append("{$(\"\")->fusion__apollo_template()}");
        }

        return result.ToString();
    }
}
