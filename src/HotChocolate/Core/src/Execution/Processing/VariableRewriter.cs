using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using HotChocolate.Execution.Options;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Execution.Processing;

/// <summary>
/// The variable rewriter is a utility that rewrites a value node and replaces all
/// occurrences of <see cref="VariableNode" /> with concrete <see cref="IValueNode" />.
/// </summary>
public static class VariableRewriter
{
    /// <summary>
    /// Rewrites <paramref name="node" /> and replaces all occurrences of
    /// <see cref="VariableNode" /> with concrete <see cref="IValueNode" />
    /// from the <paramref name="variableValues" />.
    /// </summary>
    /// <param name="node">
    /// The value that shall be rewritten.
    /// </param>
    /// <param name="type">
    /// The value type.
    /// </param>
    /// <param name="defaultValue">
    /// The argument default value.
    /// </param>
    /// <param name="variableValues">
    /// The variable values.
    /// </param>
    /// <returns>
    /// Returns a <see cref="IValueNode" /> that has no variables.
    /// </returns>
    /// <exception cref="GraphQLException">
    /// Thrown when repeated references to variables whose values are lists or objects add more
    /// than the default limit of 100,000 value nodes.
    /// </exception>
    public static IValueNode Rewrite(
        IValueNode node,
        IType type,
        IValueNode? defaultValue,
        IVariableValueCollection variableValues)
        => Rewrite(
            node,
            type,
            defaultValue,
            variableValues,
            RequestExecutorOptions.DefaultMaxAllowedRepeatedVariableNodes);

    /// <summary>
    /// Rewrites <paramref name="node" /> like
    /// <see cref="Rewrite(IValueNode, IType, IValueNode?, IVariableValueCollection)" />, and
    /// throws a <see cref="GraphQLException" /> when further references to variables whose
    /// values are lists or objects, and that <paramref name="node" /> already references, add
    /// more than <paramref name="maxAllowedRepeatedVariableNodes" /> value nodes.
    /// </summary>
    internal static IValueNode Rewrite(
        IValueNode node,
        IType type,
        IValueNode? defaultValue,
        IVariableValueCollection variableValues,
        int maxAllowedRepeatedVariableNodes)
    {
        if (node is null)
        {
            throw new ArgumentNullException(nameof(node));
        }

        if (variableValues is null)
        {
            throw new ArgumentNullException(nameof(variableValues));
        }

        var budget = new RepeatedVariableBudget(maxAllowedRepeatedVariableNodes);

        return TryRewriteValue(
            node,
            type,
            defaultValue ?? NullValueNode.Default,
            variableValues,
            ref budget,
            out var rewritten)
            ? rewritten
            : node;
    }

    private static ObjectValueNode Rewrite(
        ObjectValueNode node,
        InputObjectType type,
        IVariableValueCollection variableValues,
        ref RepeatedVariableBudget budget)
    {
        if (node.Fields.Count == 0)
        {
            return node;
        }

        if (node.Fields.Count == 1)
        {
            var oneOf = type.Directives.ContainsDirective(WellKnownDirectives.OneOf);
            var value = node.Fields[0];

            if (type.Fields.TryGetField(value.Name.Value, out var field) &&
                TryRewriteField(value, field, variableValues, ref budget, out var rewritten))
            {
                if (oneOf && rewritten.Value.Kind is SyntaxKind.NullValue)
                {
                    throw ThrowHelper.OneOfFieldMustBeNonNull(field.Coordinate);
                }

                return node.WithFields(new[] { rewritten, });
            }
            else
            {
                return node;
            }
        }

        ObjectFieldNode[]? rewrittenItems = null;

        for (var i = 0; i < node.Fields.Count; i++)
        {
            var value = node.Fields[i];

            if (type.Fields.TryGetField(value.Name.Value, out var field) &&
                TryRewriteField(value, field, variableValues, ref budget, out var rewritten))
            {
                if (rewrittenItems is null)
                {
                    rewrittenItems = new ObjectFieldNode[node.Fields.Count];
                    for (var j = 0; j < node.Fields.Count; j++)
                    {
                        rewrittenItems[j] = node.Fields[j];
                    }
                }
                rewrittenItems[i] = rewritten;
            }
            else if (rewrittenItems is not null)
            {
                rewrittenItems[i] = node.Fields[i];
            }
        }

        if (rewrittenItems is not null)
        {
            return node.WithFields(rewrittenItems);
        }

        return node;
    }

    private static bool TryRewriteField(
        ObjectFieldNode original,
        InputField field,
        IVariableValueCollection variableValues,
        ref RepeatedVariableBudget budget,
        [NotNullWhen(true)] out ObjectFieldNode? rewritten)
    {
        if (TryRewriteValue(
            original.Value,
            field.Type,
            field.DefaultValue ?? NullValueNode.Default,
            variableValues,
            ref budget,
            out var rewrittenValue))
        {
            rewritten = original.WithValue(rewrittenValue);
            return true;
        }

        rewritten = null;
        return false;
    }

    private static ObjectValueNode Rewrite(
        ObjectValueNode node,
        ListType type,
        IVariableValueCollection variableValues,
        ref RepeatedVariableBudget budget)
    {
        return TryRewriteValue(
            node,
            type.ElementType,
            NullValueNode.Default,
            variableValues,
            ref budget,
            out var rewritten) &&
            rewritten is ObjectValueNode rewrittenObj
                ? rewrittenObj
                : node;
    }

    private static ListValueNode Rewrite(
        ListValueNode node,
        ListType type,
        IVariableValueCollection variableValues,
        ref RepeatedVariableBudget budget)
    {
        if (node.Items.Count == 0)
        {
            return node;
        }

        if (node.Items.Count == 1)
        {
            return TryRewriteValue(
                node.Items[0],
                type.ElementType,
                NullValueNode.Default,
                variableValues,
                ref budget,
                out var rewritten)
                ? node.WithItems(new[] { rewritten, })
                : node;
        }

        IValueNode[]? rewrittenItems = null;

        for (var i = 0; i < node.Items.Count; i++)
        {
            if (TryRewriteValue(
                node.Items[i],
                type.ElementType,
                NullValueNode.Default,
                variableValues,
                ref budget,
                out var rewritten))
            {
                if (rewrittenItems is null)
                {
                    rewrittenItems = new IValueNode[node.Items.Count];
                    for (var j = 0; j < i; j++)
                    {
                        rewrittenItems[j] = node.Items[j];
                    }
                }
                rewrittenItems[i] = rewritten;
            }
            else if (rewrittenItems is not null)
            {
                rewrittenItems[i] = node.Items[i];
            }
        }

        if (rewrittenItems is not null)
        {
            return node.WithItems(rewrittenItems);
        }

        return node;
    }

    private static bool TryRewriteValue(
        IValueNode original,
        IType type,
        IValueNode defaultValue,
        IVariableValueCollection variableValues,
        ref RepeatedVariableBudget budget,
        [NotNullWhen(true)] out IValueNode? rewritten)
    {
        if (type.Kind == TypeKind.NonNull)
        {
            type = type.InnerType();
        }

        switch (original.Kind)
        {
            case SyntaxKind.Variable:
                rewritten = Rewrite(
                    (VariableNode)original,
                    defaultValue,
                    variableValues,
                    ref budget);
                return true;

            case SyntaxKind.ObjectValue when type.Kind == TypeKind.InputObject:
                rewritten = Rewrite(
                    (ObjectValueNode)original,
                    (InputObjectType)type,
                    variableValues,
                    ref budget);

                if (ReferenceEquals(rewritten, original))
                {
                    rewritten = null;
                    return false;
                }
                return true;

            case SyntaxKind.ObjectValue when type.Kind == TypeKind.List:
                rewritten = Rewrite(
                    (ObjectValueNode)original,
                    (ListType)type,
                    variableValues,
                    ref budget);

                if (ReferenceEquals(rewritten, original))
                {
                    rewritten = null;
                    return false;
                }
                return true;

            case SyntaxKind.ListValue when type.Kind == TypeKind.List:
                rewritten = Rewrite(
                    (ListValueNode)original,
                    (ListType)type,
                    variableValues,
                    ref budget);

                if (ReferenceEquals(rewritten, original))
                {
                    rewritten = null;
                    return false;
                }
                return true;

            default:
                rewritten = null;
                return false;
        }
    }

    private static IValueNode Rewrite(
        VariableNode node,
        IValueNode defaultValue,
        IVariableValueCollection variableValues,
        ref RepeatedVariableBudget budget)
    {
        if (!variableValues.TryGetVariable(node.Name.Value, out IValueNode? value))
        {
            return defaultValue;
        }

        value ??= NullValueNode.Default;
        budget.Charge(node.Name.Value, value);

        return value;
    }

    /// <summary>
    /// Counts the value nodes of <paramref name="value" />, stopping once the count reaches
    /// <paramref name="limit" />.
    /// </summary>
    private static int CountNodes(IValueNode value, int limit)
    {
        var count = 1;

        if (value is ListValueNode list)
        {
            for (var i = 0; i < list.Items.Count && count < limit; i++)
            {
                count += CountNodes(list.Items[i], limit - count);
            }
        }
        else if (value is ObjectValueNode obj)
        {
            for (var i = 0; i < obj.Fields.Count && count < limit; i++)
            {
                count += CountNodes(obj.Fields[i].Value, limit - count);
            }
        }

        return count;
    }

    /// <summary>
    /// Allows the first reference to each variable whose value is a list or an object in an
    /// argument value, and charges every further reference with the value nodes of that value.
    /// </summary>
    private struct RepeatedVariableBudget(int maxAllowedNodes)
    {
        private string? _firstVariable;
        private readonly int _maxAllowedNodes = maxAllowedNodes;
        private HashSet<string>? _otherVariables;
        private long _remaining = maxAllowedNodes;

        public void Charge(string variableName, IValueNode value)
        {
            if (value.Kind is not (SyntaxKind.ListValue or SyntaxKind.ObjectValue))
            {
                return;
            }

            if (_firstVariable is null)
            {
                _firstVariable = variableName;
                return;
            }

            if (!string.Equals(_firstVariable, variableName, StringComparison.Ordinal))
            {
                _otherVariables ??= new HashSet<string>(StringComparer.Ordinal);

                if (_otherVariables.Add(variableName))
                {
                    return;
                }
            }

            var limit = (int)Math.Min(_remaining + 1, int.MaxValue);
            _remaining -= CountNodes(value, limit);

            if (_remaining < 0)
            {
                throw ThrowHelper.MaxRepeatedVariableNodesOverflow(_maxAllowedNodes);
            }
        }
    }
}
