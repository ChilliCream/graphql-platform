using System.Text;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging.Contracts;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// Converts Apollo request templates to native mapping templates.
/// </summary>
internal static class ApolloTemplateConverter
{
    public static string ConvertRoute(
        string text,
        ConnectVersion version,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        ICompositionLog log)
        => Convert(text, version, bindings, log, route: true, sourceName: null, schemaName: null);

    public static string ConvertValue(
        string text,
        ConnectVersion version,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        ICompositionLog log)
        => Convert(text, version, bindings, log, route: false, sourceName: null, schemaName: null);

    public static string ConvertBaseUrl(
        string text,
        ConnectVersion version,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        ICompositionLog log,
        string sourceName,
        string schemaName)
        => Convert(text, version, bindings, log, route: false, sourceName, schemaName);

    private static string Convert(
        string text,
        ConnectVersion version,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        ICompositionLog log,
        bool route,
        string? sourceName,
        string? schemaName)
    {
        var parts = ApolloTemplateParser.Parse(text, version);
        var result = new StringBuilder();
        if (route && !parts.Any(p => p is ApolloTemplateExpression))
        {
            result.Append("{$(\"\")->fusion__apollo_template()}");
        }

        foreach (var part in parts)
        {
            if (part is ApolloTemplateLiteral literal)
            {
                result.Append(literal.Text);
            }
            else if (part is ApolloTemplateExpression expression)
            {
                if (sourceName is not null && HasDisallowedVariable(expression.Mapping))
                {
                    throw new InvalidOperationException(
                        $"The baseURL of source '{sourceName}' in schema '{schemaName}' "
                        + "can only use $config and $env.");
                }

                result.Append('{');
                result.Append(ApolloMappingConverter.ConvertTemplateExpression(
                    expression.Mapping, bindings, expression.Text, log));
                result.Append('}');
            }
        }

        return result.ToString();
    }

    private static bool HasDisallowedVariable(object? node)
        => node switch
        {
            null => false,
            ApolloVariableNode { Name: { } name } => name is not ("config" or "env"),
            ApolloMappingDocumentNode document => HasDisallowedVariable(document.Value)
                || HasDisallowedVariable(document.Selection),
            ApolloPathNode path => HasDisallowedVariable(path.Head)
                || path.Steps.Any(HasDisallowedVariable)
                || HasDisallowedVariable(path.Selection),
            ApolloExpressionHeadNode head => HasDisallowedVariable(head.Expression),
            ApolloMethodStepNode method => method.Arguments is { } arguments && arguments.Any(HasDisallowedVariable),
            ApolloSelectionListNode selection => selection.Items.Any(HasDisallowedVariable),
            ApolloPathSelectionNode selection => HasDisallowedVariable(selection.Path),
            ApolloAliasedValueNode alias => HasDisallowedVariable(alias.Value),
            ApolloAliasedGroupNode group => HasDisallowedVariable(group.Selection),
            ApolloObjectNode obj => HasDisallowedVariable(obj.Selection),
            ApolloArrayNode array => array.Items.Any(HasDisallowedVariable),
            ApolloOperatorNode op => op.Operands.Any(HasDisallowedVariable),
            _ => false
        };
}
