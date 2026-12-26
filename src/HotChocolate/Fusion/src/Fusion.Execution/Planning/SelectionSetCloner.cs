using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

internal static class SelectionSetCloner
{
    /// <summary>
    /// Returns a copy of <paramref name="original"/> in which every nested selection set is a new node.
    /// </summary>
    public static SelectionSetNode Clone(SelectionSetNode original)
        => CloneCore(original, indexBuilder: null);

    /// <summary>
    /// Returns a copy of <paramref name="original"/> in which every nested selection set is a new node
    /// that is registered in <paramref name="indexBuilder"/> as a clone of the original one.
    /// </summary>
    public static SelectionSetNode Clone(SelectionSetNode original, SelectionSetIndexBuilder indexBuilder)
        => CloneCore(original, indexBuilder);

    // Clone top-down so every nested selection set can be registered against the original node.
    // A bottom-up syntax rewrite replaces children before the parent is visited and loses that mapping.
    private static SelectionSetNode CloneCore(
        SelectionSetNode original,
        SelectionSetIndexBuilder? indexBuilder)
    {
        var clonedSelections = new ISelectionNode[original.Selections.Count];

        for (var i = 0; i < original.Selections.Count; i++)
        {
            clonedSelections[i] = CloneSelection(original.Selections[i], indexBuilder);
        }

        var cloned = new SelectionSetNode(clonedSelections);
        indexBuilder?.RegisterCloned(original, cloned);
        return cloned;
    }

    private static ISelectionNode CloneSelection(
        ISelectionNode selection,
        SelectionSetIndexBuilder? indexBuilder)
    {
        return selection switch
        {
            FieldNode field when field.SelectionSet is not null
                => field.WithSelectionSet(CloneCore(field.SelectionSet, indexBuilder)),
            InlineFragmentNode fragment
                => fragment.WithSelectionSet(CloneCore(fragment.SelectionSet, indexBuilder)),
            _ => selection
        };
    }
}
