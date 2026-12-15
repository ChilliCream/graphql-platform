using System.Text;
using HotChocolate.Fusion.ApolloConnect.Mapping;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// Prints a parsed Apollo mapping as an indented tree with one node per line.
/// </summary>
internal static class ApolloMappingTreePrinter
{
    public static string Print(ApolloMappingDocumentNode document)
    {
        var builder = new StringBuilder();

        if (document.Value is not null)
        {
            Append(builder, 0, "Value");
            PrintExpression(builder, 1, document.Value);
        }
        else
        {
            Append(builder, 0, "Selection");
            PrintItems(builder, 1, document.Selection!);
        }

        return builder.ToString().TrimEnd('\n');
    }

    private static void PrintExpression(StringBuilder builder, int depth, IApolloExpressionNode node)
    {
        switch (node)
        {
            case ApolloPathNode path:
                Append(builder, depth, "Path");
                PrintHead(builder, depth + 1, path.Head);

                foreach (var step in path.Steps)
                {
                    PrintStep(builder, depth + 1, step);
                }

                if (path.Selection is not null)
                {
                    Append(builder, depth + 1, "Selection");
                    PrintItems(builder, depth + 2, path.Selection);
                }

                break;

            case ApolloOperatorNode chain:
                Append(
                    builder,
                    depth,
                    chain.Operator is ApolloOperator.NullishCoalescing ? "Operator ??" : "Operator ?!");

                foreach (var operand in chain.Operands)
                {
                    PrintExpression(builder, depth + 1, operand);
                }

                break;

            default:
                PrintHead(builder, depth, (IApolloPathHeadNode)node);
                break;
        }
    }

    private static void PrintHead(StringBuilder builder, int depth, IApolloPathHeadNode node)
    {
        switch (node)
        {
            case ApolloVariableNode variable:
                Append(builder, depth, "Variable $" + variable.Name);
                break;

            case ApolloCurrentValueNode:
                Append(builder, depth, "CurrentValue @");
                break;

            case ApolloKeyNode key:
                Append(builder, depth, "Key " + FormatKey(key));
                break;

            case ApolloExpressionHeadNode wrapped:
                Append(builder, depth, "Expression $( )");
                PrintExpression(builder, depth + 1, wrapped.Expression);
                break;

            case ApolloStringNode text:
                Append(builder, depth, "String \"" + Escape(text.Value) + "\"");
                break;

            case ApolloNumberNode number:
                Append(builder, depth, "Number " + number.Value);
                break;

            case ApolloBooleanNode boolean:
                Append(builder, depth, boolean.Value ? "Boolean true" : "Boolean false");
                break;

            case ApolloNullNode:
                Append(builder, depth, "Null");
                break;

            case ApolloObjectNode obj:
                Append(builder, depth, "Object");
                PrintItems(builder, depth + 1, obj.Selection);
                break;

            case ApolloArrayNode array:
                Append(builder, depth, "Array");

                foreach (var item in array.Items)
                {
                    PrintExpression(builder, depth + 1, item);
                }

                break;

            default:
                throw new NotSupportedException(node.GetType().Name);
        }
    }

    private static void PrintStep(StringBuilder builder, int depth, IApolloPathStepNode node)
    {
        switch (node)
        {
            case ApolloKeyStepNode key:
                Append(builder, depth, "KeyStep " + FormatKey(key.Key));
                break;

            case ApolloOptionalStepNode:
                Append(builder, depth, "Optional ?");
                break;

            case ApolloMethodStepNode { Arguments: null } method:
                Append(builder, depth, "Method " + method.Name);
                break;

            case ApolloMethodStepNode method:
                Append(builder, depth, "Method " + method.Name + "()");

                foreach (var argument in method.Arguments.Value)
                {
                    PrintExpression(builder, depth + 1, argument);
                }

                break;

            default:
                throw new NotSupportedException(node.GetType().Name);
        }
    }

    private static void PrintItems(StringBuilder builder, int depth, ApolloSelectionListNode list)
    {
        foreach (var item in list.Items)
        {
            switch (item)
            {
                case ApolloAliasedGroupNode group:
                    Append(builder, depth, "AliasedGroup " + FormatKey(group.Alias));
                    PrintItems(builder, depth + 1, group.Selection);
                    break;

                case ApolloAliasedValueNode aliased:
                    Append(builder, depth, "AliasedValue " + FormatKey(aliased.Alias));
                    PrintExpression(builder, depth + 1, aliased.Value);
                    break;

                case ApolloPathSelectionNode { Kind: ApolloPathSelectionKind.Field } field:
                    Append(builder, depth, "Field " + field.Name);
                    PrintExpression(builder, depth + 1, field.Path);
                    break;

                case ApolloPathSelectionNode path:
                    Append(builder, depth, path.Kind.ToString());
                    PrintExpression(builder, depth + 1, path.Path);
                    break;

                default:
                    throw new NotSupportedException(item.GetType().Name);
            }
        }
    }

    private static string FormatKey(ApolloKeyNode key)
        => key.IsQuoted ? "\"" + Escape(key.Name) + "\"" : key.Name;

    private static string Escape(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");

    private static void Append(StringBuilder builder, int depth, string text)
        => builder.Append(' ', depth * 2).Append(text).Append('\n');
}
