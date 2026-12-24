using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// Enumerates externally bound variables read by a mapping, including the property paths they read.
/// </summary>
internal sealed class ApolloVariableReferences
{
    private readonly List<(string Name, ImmutableArray<ApolloKeyNode> Keys)> _items = [];

    public IReadOnlyList<(string Name, ImmutableArray<ApolloKeyNode> Keys)> Items => _items;

    public void Read(ApolloMappingDocumentNode mapping)
        => Visit(
            mapping,
            new Scope(
                null,
                null,
                ImmutableDictionary.Create<string, ImmutableArray<ApolloKeyNode>?>()));

    private ImmutableArray<ApolloKeyNode>? Visit(object? node, Scope scope)
    {
        switch (node)
        {
            case ApolloMappingDocumentNode document:
                Visit(document.Value, scope);
                Visit(document.Selection, scope);
                break;
            case ApolloPathNode path:
                return VisitPath(path, scope);
            case ApolloExpressionHeadNode head:
                return Visit(head.Expression, scope);
            case ApolloPathSelectionNode item:
                Visit(item.Path, scope);
                break;
            case ApolloAliasedValueNode alias:
                Visit(alias.Value, scope);
                break;
            case ApolloAliasedGroupNode group:
                Visit(group.Selection, scope);
                break;
            case ApolloObjectNode obj:
                Visit(obj.Selection, scope);
                break;
            case ApolloArrayNode array:
                foreach (var item in array.Items)
                {
                    Visit(item, scope);
                }

                break;
            case ApolloOperatorNode op:
                foreach (var operand in op.Operands)
                {
                    Visit(operand, scope);
                }

                break;
            case ApolloSelectionListNode selection:
                foreach (var item in selection.Items)
                {
                    Visit(item, scope);
                }

                break;
        }

        return null;
    }

    private ImmutableArray<ApolloKeyNode>? VisitPath(ApolloPathNode path, Scope scope)
    {
        ImmutableArray<ApolloKeyNode>? batchPath;
        switch (path.Head)
        {
            case ApolloVariableNode { Name: { } name }:
                if (!scope.Locals.TryGetValue(name, out batchPath))
                {
                    if (name == "batch")
                    {
                        _items.Add((name, []));
                        batchPath = [];
                    }
                    else
                    {
                        var keys = path.Steps.TakeWhile(step => step is ApolloKeyStepNode)
                            .Select(step => ((ApolloKeyStepNode)step).Key);
                        _items.Add((name, [.. keys]));
                    }
                }

                break;
            case ApolloVariableNode:
                batchPath = scope.Root;
                break;
            case ApolloCurrentValueNode:
                batchPath = scope.Current;
                break;
            case ApolloKeyNode key:
                batchPath = scope.Root?.Add(key);
                break;
            default:
                batchPath = Visit(path.Head, scope);
                break;
        }

        var readsKey = batchPath.HasValue && path.Head is ApolloKeyNode;
        foreach (var step in path.Steps)
        {
            if (step is ApolloKeyStepNode property && batchPath is { } parent)
            {
                batchPath = parent.Add(property.Key);
                readsKey = true;
            }
            else if (step is ApolloMethodStepNode method)
            {
                RecordRead();
                batchPath = VisitMethod(method, batchPath, ref scope);
            }
        }

        RecordRead();
        if (path.Selection is { } selection)
        {
            Visit(selection, scope with { Root = batchPath, Current = batchPath });
            return null;
        }

        return batchPath;

        void RecordRead()
        {
            if (readsKey && batchPath is { } keys)
            {
                _items.Add(("batch", keys));
                readsKey = false;
            }
        }
    }

    private ImmutableArray<ApolloKeyNode>? VisitMethod(
        ApolloMethodStepNode method,
        ImmutableArray<ApolloKeyNode>? receiver,
        ref Scope scope)
    {
        if (method.Name == "get" && receiver is { } batchPath)
        {
            if (method.Arguments is [ApolloStringNode property])
            {
                var key = new ApolloKeyNode(property.Location, property.Value, IsQuoted: true);
                batchPath = batchPath.Add(key);
                _items.Add(("batch", batchPath));
                return batchPath;
            }

            if (method.Arguments is [ApolloNumberNode])
            {
                return batchPath;
            }

            throw Fusion.ThrowHelper.ApolloUnresolvedBatchGet(method.Location);
        }

        var argumentScope = scope with { Current = receiver };
        if (method.Arguments is { } arguments)
        {
            if (method.Name == "as" && arguments is [{ } target, ..]
                && target is ApolloPathNode
                {
                    Head: ApolloVariableNode { Name: { } local },
                    Steps.IsEmpty: true,
                    Selection: null
                })
            {
                var binding = arguments.Length == 2 ? Visit(arguments[1], argumentScope) : receiver;
                scope = scope with { Locals = scope.Locals.SetItem(local, binding) };
                return receiver;
            }

            ImmutableArray<ApolloKeyNode>? result = null;
            foreach (var argument in arguments)
            {
                result = Visit(argument, argumentScope);
            }

            if (method.Name == "map" && arguments.Length == 1)
            {
                return result;
            }
        }

        return method.Name is "first" or "last" or "slice" or "filter" or "find" ? receiver : null;
    }

    private sealed record Scope(
        ImmutableArray<ApolloKeyNode>? Root,
        ImmutableArray<ApolloKeyNode>? Current,
        ImmutableDictionary<string, ImmutableArray<ApolloKeyNode>?> Locals);
}
