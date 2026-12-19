using System.Collections.Immutable;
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
                    throw HotChocolate.Fusion.ThrowHelper.ApolloBaseUrlDisallowedVariable(
                        sourceName,
                        schemaName);
                }

                result.Append('{');
                try
                {
                    result.Append(ApolloMappingConverter.ConvertTemplateExpression(
                        expression.Mapping, bindings, expression.Text, log));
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

    public static bool HasDisallowedVariable(ApolloMappingDocumentNode mapping)
        => HasDisallowedVariable(mapping, []);

    private static bool HasDisallowedVariable(object? node, ImmutableHashSet<string> locals)
        => node switch
        {
            null => false,
            ApolloVariableNode { Name: { } name } =>
                name is not ("config" or "env") && !locals.Contains(name),
            ApolloMappingDocumentNode document => HasDisallowedVariable(document.Value, locals)
                || HasDisallowedVariable(document.Selection, locals),
            ApolloPathNode path => HasDisallowedVariableInPath(path, locals),
            ApolloExpressionHeadNode head => HasDisallowedVariable(head.Expression, locals),
            ApolloMethodStepNode method => method.Arguments is { } arguments
                && arguments.Any(argument => HasDisallowedVariable(argument, locals)),
            ApolloSelectionListNode selection =>
                selection.Items.Any(item => HasDisallowedVariable(item, locals)),
            ApolloPathSelectionNode selection => HasDisallowedVariable(selection.Path, locals),
            ApolloAliasedValueNode alias => HasDisallowedVariable(alias.Value, locals),
            ApolloAliasedGroupNode group => HasDisallowedVariable(group.Selection, locals),
            ApolloObjectNode obj => HasDisallowedVariable(obj.Selection, locals),
            ApolloArrayNode array => array.Items.Any(item => HasDisallowedVariable(item, locals)),
            ApolloOperatorNode op =>
                op.Operands.Any(operand => HasDisallowedVariable(operand, locals)),
            _ => false
        };

    private static bool HasDisallowedVariableInPath(
        ApolloPathNode path,
        ImmutableHashSet<string> locals)
    {
        if (HasDisallowedVariable(path.Head, locals))
        {
            return true;
        }

        foreach (var step in path.Steps)
        {
            if (step is ApolloMethodStepNode { Name: "as", Arguments: { Length: 1 or 2 } arguments }
                && arguments[0] is ApolloPathNode
                {
                    Head: ApolloVariableNode { Name: { } name },
                    Steps.IsEmpty: true,
                    Selection: null
                })
            {
                if (arguments.Length == 2 && HasDisallowedVariable(arguments[1], locals))
                {
                    return true;
                }

                locals = locals.Add(name);
            }
            else if (HasDisallowedVariable(step, locals))
            {
                return true;
            }
        }

        return HasDisallowedVariable(path.Selection, locals);
    }
}
