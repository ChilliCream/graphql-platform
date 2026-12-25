using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning.Partitioners;

/// <summary>
/// Splits a mutation root field that is a replicated mutation group into one root selection per
/// owning connector. A replicated mutation group is a mutation root field without arguments whose
/// object type groups fields of several Map or HTTP connector source schemas generated from the
/// same authored schema, each connector attached to exactly one field below the group.
/// </summary>
internal static class ReplicatedMutationGroupPartitioner
{
    /// <summary>
    /// Tries to partition a mutation root selection by the connector that owns each selected field,
    /// so that the serial executor runs every owner as its own mutation step.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> with one root selection per owner; <see langword="false"/> when the
    /// selection is not a replicated mutation group, when a source of the root field is not a
    /// direct Map or HTTP connector owner with a unique field attachment below the mutation type,
    /// when the owners come from different authored schemas, when a selected field cannot be
    /// assigned to one owner, or when the selection reaches fewer than two owners.
    /// </returns>
    public static bool TryPartition(
        FusionSchemaDefinition schema,
        FusionObjectTypeDefinition mutationType,
        ISelectionNode selection,
        SelectionSetIndexBuilder index,
        [NotNullWhen(true)]
        out List<(string SourceSchemaName, ISelectionNode Selection)>? partitions)
    {
        partitions = null;
        if (selection is InlineFragmentNode { SelectionSet.Selections: [var inner] } fragment
            && IsStructuralFragment(fragment, mutationType))
        {
            if (!TryPartition(schema, mutationType, inner, index, out partitions))
            {
                return false;
            }

            for (var i = 0; i < partitions.Count; i++)
            {
                var (owner, child) = partitions[i];
                var branch = fragment.SelectionSet.WithSelections([child]);
                index.Register(fragment.SelectionSet, branch);
                partitions[i] = (owner, fragment.WithSelectionSet(branch));
            }

            return true;
        }

        if (selection is not FieldNode { SelectionSet: { } children } root
            || !mutationType.Fields.TryGetField(root.Name.Value, out var rootField)
            || rootField.Sources.Count < 2
            || !TryGetWrapperType(root, rootField, out var groupType))
        {
            return false;
        }

        if (!TryGetOwners(schema, mutationType, groupType, rootField, out var owners))
        {
            return false;
        }

        if (!TryProject(children, groupType, rootField, out var projected) || projected.Count < 2)
        {
            return false;
        }

        partitions = [];
        foreach (var (owner, selections) in projected)
        {
            partitions.Add((owner, root.WithSelectionSet(CreateBranch(children, selections))));
        }

        return true;

        bool TryProject(
            SelectionSetNode selectionSet,
            FusionObjectTypeDefinition type,
            FusionOutputFieldDefinition wrapper,
            out Dictionary<string, List<ISelectionNode>> result)
        {
            result = [with(StringComparer.Ordinal)];
            List<(string Owner, ISelectionNode Selection)> branches = [];
            foreach (var child in selectionSet.Selections)
            {
                switch (child)
                {
                    case FieldNode { Name.Value: IntrospectionFieldNames.TypeName }:
                        branches.Add((string.Empty, child));
                        break;

                    case InlineFragmentNode inline when IsStructuralFragment(inline, type):
                        if (!TryProject(
                            inline.SelectionSet, type, wrapper, out var fragmentBranches))
                        {
                            return false;
                        }

                        foreach (var (owner, selections) in fragmentBranches)
                        {
                            branches.Add((owner, inline.WithSelectionSet(
                                CreateBranch(inline.SelectionSet, selections))));
                        }

                        break;

                    case FieldNode field
                        when type.Fields.TryGetField(field.Name.Value, out var definition):
                        if (definition.Sources.Count == 1
                            && definition.Sources.Members[0] is var source
                            && IsDirectOwner(source)
                            && owners.TryGetValue(source.SchemaName, out var ownership)
                            && ownership.Attachment
                                == new SchemaCoordinate(type.Name, definition.Name)
                            && wrapper.Sources.ContainsSchema(source.SchemaName))
                        {
                            branches.Add((source.SchemaName, field));
                            break;
                        }

                        if (!TryGetWrapperType(field, definition, out var nestedType)
                            || !IsOwnedStructuralHop(definition, wrapper)
                            || !TryProject(
                                field.SelectionSet!, nestedType, definition, out var nestedBranches)
                            || nestedBranches.ContainsKey(string.Empty))
                        {
                            return false;
                        }

                        foreach (var (owner, selections) in nestedBranches)
                        {
                            branches.Add((owner, field.WithSelectionSet(
                                CreateBranch(field.SelectionSet!, selections))));
                        }

                        break;

                    default:
                        return false;
                }
            }

            // Put wrapper introspection on one existing branch, preferring a local Map over HTTP.
            var typenameOwner = string.Empty;
            foreach (var (owner, _) in branches)
            {
                if (owner.Length == 0)
                {
                    continue;
                }

                if (typenameOwner.Length == 0)
                {
                    typenameOwner = owner;
                }

                if (owners[owner].Connector is MapConnectorDefinition)
                {
                    typenameOwner = owner;
                    break;
                }
            }

            foreach (var (owner, child) in branches)
            {
                var key = owner.Length == 0 ? typenameOwner : owner;
                if (!result.TryGetValue(key, out var selections))
                {
                    selections = [];
                    result.Add(key, selections);
                }

                selections.Add(child);
            }

            return true;
        }

        bool IsOwnedStructuralHop(
            FusionOutputFieldDefinition field, FusionOutputFieldDefinition parent)
        {
            foreach (var source in field.Sources)
            {
                if (!IsDirectOwner(source)
                    || !parent.Sources.ContainsSchema(source.SchemaName)
                    || !owners.TryGetValue(source.SchemaName, out var ownership)
                    || ownership.Attachment
                        == new SchemaCoordinate(field.DeclaringType.Name, field.Name))
                {
                    return false;
                }
            }

            return field.Sources.Count > 0;
        }

        SelectionSetNode CreateBranch(SelectionSetNode original, List<ISelectionNode> selections)
        {
            var branch = original.WithSelections(selections);
            index.Register(original, branch);
            return branch;
        }
    }

    private static bool TryGetOwners(
        FusionSchemaDefinition schema,
        FusionObjectTypeDefinition mutationType,
        FusionObjectTypeDefinition groupType,
        FusionOutputFieldDefinition rootField,
        [NotNullWhen(true)] out Dictionary<
            string,
            (ConnectorDefinition Connector, SchemaCoordinate Attachment)>? owners)
    {
        // The collections are created only once the first source passed the owner checks, so a
        // plain GraphQL mutation root declines without allocating.
        HashSet<SchemaCoordinate>? attachments = null;
        string? origin = null;
        owners = null;
        foreach (var source in rootField.Sources.Members)
        {
            if (!IsDirectOwner(source)
                || !schema.TryGetConnector(source.SchemaName, out var connector)
                || connector.SourceSchema.Name != source.SchemaName
                || connector.SourceSchema.Origin is not { Length: > 0 } sourceOrigin
                || (origin is not null && origin != sourceOrigin)
                || connector.SourceSchema.ConnectorKind
                    is not (ConnectorKindNames.Map or ConnectorKindNames.Http)
                || !schema.TryGetConnectorAttachment(source.SchemaName, out var attachment)
                || attachment.MemberName is null
                || attachment.Name == mutationType.Name
                || !(attachments ??= []).Add(attachment)
                || !ReachesAttachment(groupType, source.SchemaName, attachment, []))
            {
                return false;
            }

            origin = sourceOrigin;
            owners ??= [with(StringComparer.Ordinal)];
            owners.Add(source.SchemaName, (connector, attachment));
        }

        return owners is not null;
    }

    private static bool ReachesAttachment(
        FusionObjectTypeDefinition type,
        string owner,
        SchemaCoordinate attachment,
        HashSet<string> visited)
    {
        if (!visited.Add(type.Name))
        {
            return false;
        }

        if (type.Name == attachment.Name
            && type.Fields.TryGetField(attachment.MemberName!, out var attachedField)
            && attachedField.Sources.Count == 1
            && attachedField.Sources.TryGetMember(owner, out var source)
            && IsDirectOwner(source))
        {
            return true;
        }

        foreach (var field in type.Fields)
        {
            if (field.Arguments.Count == 0
                && field.Type.NullableType() is FusionObjectTypeDefinition nestedType
                && field.Sources.TryGetMember(owner, out var nestedSource)
                && IsDirectOwner(nestedSource)
                && ReachesAttachment(nestedType, owner, attachment, visited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetWrapperType(
        FieldNode selection,
        FusionOutputFieldDefinition field,
        [NotNullWhen(true)] out FusionObjectTypeDefinition? type)
    {
        type = field.Type.NullableType() as FusionObjectTypeDefinition;
        return type is not null
            && selection.SelectionSet is not null
            && field.Arguments.Count == 0
            && HasOnlyConditions(selection.Directives);
    }

    private static bool IsDirectOwner(SourceOutputField source)
        => !source.IsExternal
            && !source.IsSourceExternal
            && source.Requirements is null
            && source.Provides is null
            && source.SourceTypeName is null
            && source.EventStreamDirective is null;

    private static bool IsStructuralFragment(
        InlineFragmentNode fragment, FusionObjectTypeDefinition type)
        => (fragment.TypeCondition is null || fragment.TypeCondition.Name.Value == type.Name)
            && HasOnlyConditions(fragment.Directives);

    private static bool HasOnlyConditions(IReadOnlyList<DirectiveNode> directives)
    {
        for (var i = 0; i < directives.Count; i++)
        {
            if (directives[i].Name.Value
                is not (DirectiveNames.Skip.Name or DirectiveNames.Include.Name))
            {
                return false;
            }
        }

        return true;
    }
}
