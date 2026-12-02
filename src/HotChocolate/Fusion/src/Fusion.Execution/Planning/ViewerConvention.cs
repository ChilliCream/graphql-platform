using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// Describes the viewer convention, under which cross-subgraph viewer fields are resolved
/// through <c>Query.viewer</c>.
/// </summary>
internal static class ViewerConvention
{
    /// <summary>
    /// Determines whether the selection set consists of exactly one plain <c>viewer</c> field.
    /// </summary>
    internal static bool IsViewerRootSelection(SelectionSetNode selectionSet)
        => selectionSet.Selections is [FieldNode field] && IsViewerFieldSelection(field);

    /// <summary>
    /// Determines whether the field is a <c>viewer</c> field without alias, arguments or directives.
    /// </summary>
    internal static bool IsViewerFieldSelection(FieldNode field)
        => field is
        {
            Name.Value: "viewer",
            Alias: null,
            Arguments.Count: 0,
            Directives.Count: 0
        };

    /// <summary>
    /// Determines whether the source schema resolves the <c>viewer</c> field on the query root type.
    /// </summary>
    internal static bool HasViewerQueryRoot(
        string schemaName,
        FusionSchemaDefinition compositeSchema)
        => compositeSchema.TryGetFieldResolution(
            compositeSchema.QueryType,
            "viewer",
            out var viewerResolution)
            && viewerResolution.ContainsSchema(schemaName);
}
