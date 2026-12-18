using System.Collections.Immutable;
using HotChocolate.Fusion.Language;
using HotChocolate.Language;
using HotChocolate.Types;
using DependencyRewriter = HotChocolate.Fusion.Rewriters.ValueSelectionToSelectionSetRewriter;

namespace HotChocolate.Fusion.Types.Rewriters;

public sealed class ValueSelectionToSelectionSetRewriter(
    FusionSchemaDefinition schema)
{
    private readonly MergeSelectionSetRewriter _mergeSelectionSetRewriter
        = new(schema);

    /// <summary>
    /// Turns a value selection into a selection set rooted at the given type. Context paths
    /// add no selections, and a path whose object or list selection reads only contexts selects
    /// <c>__typename</c>.
    /// </summary>
    /// <param name="node">The value selection to convert.</param>
    /// <param name="type">The type the selection set is rooted at.</param>
    /// <returns>
    /// The selection set, or one without selections if the value selection only reads from
    /// contexts.
    /// </returns>
    public SelectionSetNode Rewrite(IValueSelectionNode node, ITypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(type);

        if (Visit(node) is not { } selection)
        {
            return new SelectionSetNode([]);
        }

        return _mergeSelectionSetRewriter.Merge([new SelectionSetNode([selection])], type);
    }

    /// <summary>
    /// Turns the value selections into a single selection set rooted at the given type.
    /// Context paths add no selections, and a path whose object or list selection reads only
    /// contexts selects <c>__typename</c>.
    /// </summary>
    /// <param name="nodes">The value selections to convert.</param>
    /// <param name="type">The type the selection set is rooted at.</param>
    /// <returns>
    /// The selection set, or one without selections if the value selections only read from
    /// contexts.
    /// </returns>
    public SelectionSetNode Rewrite(IEnumerable<IValueSelectionNode> nodes, ITypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);

        var selections = new List<ISelectionNode>();
        var count = 0;

        foreach (var node in nodes)
        {
            count++;

            if (Visit(node) is { } selection)
            {
                selections.Add(selection);
            }
        }

        if (count == 0)
        {
            throw new ArgumentException(
                "At least one value selection is required.");
        }

        if (selections.Count == 0)
        {
            return new SelectionSetNode([]);
        }

        return _mergeSelectionSetRewriter.Merge([new SelectionSetNode(selections)], type);
    }

    /// <summary>
    /// Turns the value selections into a single selection set without using a schema, so it can
    /// run before the schema is built. Unlike the schema-based overloads, it does not merge or
    /// remove duplicate selections. Context paths add no selections, and a path whose object or
    /// list selection reads only contexts selects <c>__typename</c>.
    /// </summary>
    /// <param name="nodes">
    /// The value selections to convert.
    /// </param>
    /// <returns>
    /// A selection set that represents the given value selections.
    /// </returns>
    public static SelectionSetNode Rewrite(IEnumerable<IValueSelectionNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var selections = new List<ISelectionNode>();

        foreach (var node in nodes)
        {
            if (Visit(node) is { } selection)
            {
                Flatten(selection, selections);
            }
        }

        return new SelectionSetNode(selections);
    }

    /// <summary>
    /// Collects the selections that the context paths of the value selections read, grouped by
    /// context name. Each selection set is rooted at the value that the context sets.
    /// </summary>
    /// <param name="nodes">
    /// The value selections to convert.
    /// </param>
    /// <returns>
    /// One selection set per context name, empty if the value selections have no context path.
    /// </returns>
    public static ImmutableDictionary<string, SelectionSetNode> RewriteContextPaths(
        IEnumerable<IValueSelectionNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var contexts = DependencyRewriter.CollectContextSelections(nodes);

        if (contexts is null)
        {
#if NET10_0_OR_GREATER
            return [];
#else
            return ImmutableDictionary<string, SelectionSetNode>.Empty;
#endif
        }

        var builder = ImmutableDictionary.CreateBuilder<string, SelectionSetNode>(StringComparer.Ordinal);

        foreach (var (name, selections) in contexts)
        {
            builder.Add(name, new SelectionSetNode(selections));
        }

        return builder.ToImmutable();
    }

    private static void Flatten(ISelectionNode selection, List<ISelectionNode> selections)
    {
        // An inline fragment without a type condition only groups selections, so we inline its
        // members to keep the resulting selection list flat. Type-conditioned inline fragments and
        // fields are preserved as-is.
        if (selection is InlineFragmentNode { TypeCondition: null } inlineFragment)
        {
            foreach (var inner in inlineFragment.SelectionSet.Selections)
            {
                Flatten(inner, selections);
            }

            return;
        }

        selections.Add(selection);
    }

    internal static bool IsParentContext(string name) => DependencyRewriter.IsParentContext(name);

    private static ISelectionNode? Visit(IValueSelectionNode node)
        => DependencyRewriter.Visit(node);
}
