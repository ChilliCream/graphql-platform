using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning.Partitioners;

internal sealed class SelectionSetPartitioner(FusionSchemaDefinition schema)
{
    // An active entry-key scope whose coverage node carries no sub-selection: nothing
    // underneath is covered, but the scope itself stays active.
    private static readonly SelectionSetNode s_emptyEntryKeyCoverage = new([]);

    public SelectionSetPartitionerResult Partition(
        SelectionSetPartitionerInput input)
        => Partition(input, providesScope: null);

    /// <summary>
    /// Partitions the selection set of a nested path. <paramref name="providesScope"/> holds what the
    /// <c>@provides</c> directives above the path provide, or <c>null</c> if they provide nothing.
    /// </summary>
    public SelectionSetPartitionerResult Partition(
        SelectionSetPartitionerInput input,
        ProvidesScope? providesScope)
    {
        var context = new Context
        {
            SchemaName = input.SchemaName,
            RootPath = input.SelectionSet.Path,
            SelectionSetIndex = input.SelectionSetIndex,
            PruneUnprovidedAbstractBranches = input.PruneUnprovidedAbstractBranches,
            TreatSourceExternalAsUnresolvable = input.TreatSourceExternalAsUnresolvable
        };

        var (resolvable, _) =
            RewriteSelectionSet(
                context,
                input.SelectionSet.Type,
                input.SelectionSet.Node,
                input.ProvidedSelectionSet ?? providesScope?.Fields,
                // An incoming provided set is the complete data an event stream message already
                // delivers, so fields it does not cover are spilled. A @provides scope, in
                // contrast, is partial: it is layered on native ownership.
                input.ProvidedSelectionSet is not null
                    ? ProvidedCoverage.Complete
                    : ProvidedCoverage.Partial,
                providerSchemas: schema.ShareableFieldRuntimeTypeRouting
                    is ShareableFieldRuntimeTypeRouting.CommonRuntimeTypes
                        ? ImmutableHashSet.Create(StringComparer.Ordinal, input.SchemaName)
                        : null,
                entryKeyCoverage: input.EntryKeyCoverage);

        if (providesScope is { Conditions.Length: > 0 } && resolvable is not null)
        {
            resolvable = AddProvidesConditions(context, input.SelectionSet.Type, resolvable, providesScope);
        }

        return new SelectionSetPartitionerResult(
            resolvable,
            context.Unresolvable,
            context.FieldsWithRequirements,
            context.SelectionSetIndex);
    }

    /// <summary>
    /// Gets the fields that the <c>@provides</c> directives above a selection set of
    /// <paramref name="root"/> provide to it in the source schema, or <c>null</c> if there are none
    /// or if the selection set occurs more than once with different provided fields. The
    /// <paramref name="type"/> is the type of the selection set when there are provided fields.
    /// </summary>
    public SelectionSetNode? GetProvidedFields(
        string schemaName,
        SelectionSetNode root,
        ITypeDefinition rootType,
        uint selectionSetId,
        ISelectionSetIndex index,
        out ITypeDefinition type)
    {
        SelectionSetNode? fields = null;
        type = rootType;
        TryCollectProvidedFields(
            schemaName,
            root,
            rootType,
            provided: null,
            selectionSetId,
            index,
            ref fields,
            ref type);
        return fields;
    }

    /// <summary>
    /// Gets the <paramref name="provided"/> fields that a reader of <paramref name="readerType"/> can
    /// select in a selection set of <paramref name="type"/>, or <c>null</c> if there are none. A field
    /// provided below a type condition is one of them only when <paramref name="readerType"/> is an
    /// object type that meets the condition.
    /// </summary>
    public SelectionSetNode? GetFieldsProvidedOnType(
        ITypeDefinition type,
        ITypeDefinition readerType,
        SelectionSetNode? provided)
    {
        if (provided is null || !type.IsAbstractType())
        {
            return provided;
        }

        // A reader of an object type also reads the fields provided below its type condition.
        var providedType = readerType.Kind is TypeKind.Object && type.IsAssignableFrom(readerType)
            ? readerType
            : type;
        var fields = GetProvidedSelectionSet(providedType, provided)!.Selections.OfType<FieldNode>().ToArray();
        return fields.Length > 0 ? new SelectionSetNode(fields) : null;
    }

    // Returns false when the fields are settled as null and no other occurrence can change that.
    private bool TryCollectProvidedFields(
        string schemaName,
        SelectionSetNode selectionSet,
        ITypeDefinition type,
        SelectionSetNode? provided,
        uint selectionSetId,
        ISelectionSetIndex index,
        ref SelectionSetNode? fields,
        ref ITypeDefinition fieldsType)
    {
        if (index.IsRegistered(selectionSet) && index.GetId(selectionSet) == selectionSetId)
        {
            if (provided is null
                || (fields is not null && !SyntaxComparer.BySyntax.Equals(fields, provided)))
            {
                fields = null;
                return false;
            }

            fields = provided;
            fieldsType = type;
            return true;
        }

        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            if (TryEnterProvidesScope(
                    schemaName,
                    selectionSet.Selections[i],
                    type,
                    provided,
                    out var childSelectionSet,
                    out var childType,
                    out var childProvided)
                && !TryCollectProvidedFields(
                    schemaName,
                    childSelectionSet,
                    childType,
                    childProvided,
                    selectionSetId,
                    index,
                    ref fields,
                    ref fieldsType))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Steps from a selection set of <paramref name="type"/> with the <paramref name="provided"/> fields
    /// into the selection set of <paramref name="selection"/>. Returns <c>false</c> if it has none.
    /// </summary>
    public bool TryEnterProvidesScope(
        string schemaName,
        ISelectionNode selection,
        ITypeDefinition type,
        SelectionSetNode? provided,
        [NotNullWhen(true)] out SelectionSetNode? childSelectionSet,
        [NotNullWhen(true)] out ITypeDefinition? childType,
        out SelectionSetNode? childProvided)
    {
        switch (selection)
        {
            case FieldNode { SelectionSet: { } fieldSelectionSet } fieldNode
                when type is FusionComplexTypeDefinition complexType
                    && complexType.Fields.TryGetField(
                        fieldNode.Name.Value,
                        allowInaccessibleFields: true,
                        out var field):
                field.Sources.TryGetMember(schemaName, out var source);
                childSelectionSet = fieldSelectionSet;
                childType = field.Type.AsTypeDefinition();
                childProvided = MergeProvidedSelectionSets(
                    provided is null
                        ? null
                        : GetProvidedField(fieldNode, GetProvidedSelectionSet(type, provided))?.SelectionSet,
                    source?.Provides);
                return true;

            case InlineFragmentNode fragment:
                childSelectionSet = fragment.SelectionSet;
                childType = fragment.TypeCondition is null
                    ? type
                    : schema.Types.GetType(fragment.TypeCondition.Name.Value, allowInaccessibleFields: true);
                childProvided = GetProvidedSelectionSet(childType, provided);
                return true;

            default:
                childSelectionSet = null;
                childType = null;
                childProvided = null;
                return false;
        }
    }

    // Adds the conditions of the scope to the selections that the source schema can only resolve
    // because of a field in the scope.
    private SelectionSetNode AddProvidesConditions(
        Context context,
        ITypeDefinition type,
        SelectionSetNode selectionSet,
        ProvidesScope scope)
    {
        var selections = new List<ISelectionNode>(selectionSet.Selections.Count);

        foreach (var selection in selectionSet.Selections)
        {
            selections.Add(
                NeedsProvidedField(context.SchemaName, type, selection, scope.Fields)
                    ? AddConditions(context, selection, scope.Conditions)
                    : selection);
        }

        var conditional = selectionSet.WithSelections(selections);
        context.Register(selectionSet, conditional);
        return conditional;
    }

    private bool NeedsProvidedField(
        string schemaName,
        ITypeDefinition type,
        ISelectionNode selection,
        SelectionSetNode? provided)
    {
        if (selection is InlineFragmentNode fragment)
        {
            var fragmentType = fragment.TypeCondition is null
                ? type
                : schema.Types.GetType(fragment.TypeCondition.Name.Value, allowInaccessibleFields: true);

            return fragment.SelectionSet.Selections.Any(
                child => NeedsProvidedField(schemaName, fragmentType, child, provided));
        }

        if (selection is not FieldNode fieldNode
            || GetProvidedField(fieldNode, GetProvidedSelectionSet(type, provided)) is not { } providedField
            || !((FusionComplexTypeDefinition)type).Fields.TryGetField(
                fieldNode.Name.Value,
                allowInaccessibleFields: true,
                out var field))
        {
            return false;
        }

        if (!field.Sources.TryGetMember(schemaName, out var source) || source.IsExternal)
        {
            return true;
        }

        return fieldNode.SelectionSet?.Selections.Any(
            child => NeedsProvidedField(
                schemaName,
                field.Type.AsTypeDefinition(),
                child,
                providedField.SelectionSet)) == true;
    }

    // A directive can only occur once on a selection, so each of several conditions gets a
    // fragment of its own.
    private static ISelectionNode AddConditions(
        Context context,
        ISelectionNode selection,
        ExecutionNodeCondition[] conditions)
    {
        if (conditions is [var condition])
        {
            return selection switch
            {
                FieldNode field => field.WithDirectives([.. field.Directives, condition.Directive!]),
                InlineFragmentNode fragment
                    => fragment.WithDirectives([.. fragment.Directives, condition.Directive!]),
                _ => selection
            };
        }

        return WrapInExtraConditions(context, new SelectionSetNode([selection]), conditions, 0).Selections[0];
    }

    private static ExecutionNodeCondition[]? ExtractDirectiveConditions(
        IReadOnlyList<DirectiveNode> directives)
    {
        List<ExecutionNodeCondition>? conditions = null;

        foreach (var directive in directives)
        {
            var passingValue = directive.Name.Value switch
            {
                "skip" => false,
                "include" => true,
                _ => (bool?)null
            };

            if (passingValue.HasValue
                && directive.Arguments.Count > 0
                && directive.Arguments[0].Value is VariableNode variable)
            {
                conditions ??= [];
                conditions.Add(new ExecutionNodeCondition
                {
                    VariableName = variable.Name.Value,
                    PassingValue = passingValue.Value,
                    Directive = directive
                });
            }
        }

        return conditions?.ToArray();
    }

    private (SelectionSetNode?, SelectionSetNode?) RewriteSelectionSet(
        Context context,
        ITypeDefinition type,
        SelectionSetNode selectionSetNode,
        SelectionSetNode? providedSelectionSetNode,
        ProvidedCoverage coverage,
        FusionObjectTypeDefinition? narrowedSourceType = null,
        ImmutableHashSet<string>? providerSchemas = null,
        ImmutableHashSet<string>? allowedRuntimeTypes = null,
        SelectionSetNode? entryKeyCoverage = null)
    {
        var complexType = type as FusionComplexTypeDefinition;
        List<ISelectionNode>? resolvableSelections = null;
        List<ISelectionNode>? unresolvableSelections = null;

        // When the selection set type is an @interfaceObject stand-in in this schema, values here
        // are opaque: the schema holds no authoritative concrete type. Both __typename and any type
        // condition are spilled and recovered through the covering interface lookup on a
        // concrete-aware schema rather than resolved from the stand-in.
        var isInterfaceObjectContext =
            type is FusionInterfaceTypeDefinition interfaceContextType
            && interfaceContextType.Sources.TryGetMember(context.SchemaName, out var interfaceContextSource)
            && interfaceContextSource.IsInterfaceObject;

        providedSelectionSetNode = GetProvidedSelectionSet(type, providedSelectionSetNode);

        context.Nodes.Push(selectionSetNode);

        for (var i = 0; i < selectionSetNode.Selections.Count; i++)
        {
            switch (selectionSetNode.Selections[i])
            {
                case FieldNode fieldNode:
                {
                    // The __typename field is available on all subgraphs, so we always treat it as resolvable.
                    // We need to check it like this to also handle the union { __typename } case.
                    // The one exception is an @interfaceObject stand-in context, where __typename is
                    // opaque and must be recovered through the covering interface lookup.
                    if (fieldNode.Name.Value.Equals(IntrospectionFieldNames.TypeName))
                    {
                        if (isInterfaceObjectContext)
                        {
                            CompleteSelection(fieldNode, null, fieldNode, i);
                        }
                        else
                        {
                            CompleteSelection(fieldNode, fieldNode, null, i);
                        }
                    }
                    else
                    {
                        if (type == schema.QueryType)
                        {
                            var field = complexType!.Fields.GetField(fieldNode.Name.Value, allowInaccessibleFields: true);

                            if (field.IsIntrospectionField)
                            {
                                CompleteSelection(fieldNode, null, null, i);
                                continue;
                            }
                        }

                        var fieldConditions = ExtractDirectiveConditions(fieldNode.Directives);
                        var savedCount = context.PushConditions(fieldConditions);

                        var (resolvable, unresolvable) =
                            RewriteFieldNode(
                                context,
                                complexType!,
                                fieldNode,
                                GetProvidedField(fieldNode, providedSelectionSetNode),
                                coverage,
                                providerSchemas,
                                entryKeyCoverage);

                        context.PopConditions(savedCount);

                        CompleteSelection(fieldNode, resolvable, unresolvable, i);
                    }
                    break;
                }

                case InlineFragmentNode inlineFragmentNode:
                {
                    var fragmentConditions = ExtractDirectiveConditions(inlineFragmentNode.Directives);
                    var savedCount = context.PushConditions(fragmentConditions);

                    {
                        var (resolvable, unresolvable) =
                            RewriteFragmentNode(
                                context,
                                type,
                                inlineFragmentNode,
                                providedSelectionSetNode,
                                coverage,
                                narrowedSourceType,
                                providerSchemas,
                                allowedRuntimeTypes,
                                entryKeyCoverage);

                        CompleteSelection(inlineFragmentNode, resolvable, unresolvable, i);
                    }

                    context.PopConditions(savedCount);
                    break;
                }
            }
        }

        context.Nodes.Pop();

        var isAbstractType = type.NamedType().IsAbstractType();

        if (resolvableSelections is null && unresolvableSelections is null && !isAbstractType)
        {
            return (selectionSetNode, null);
        }

        if (unresolvableSelections is not null)
        {
            // When we have unresolvable selections on an abstract type, check if inner
            // recursive calls already pushed type-specific entries (from inline fragments)
            // to the unresolvable stack. If so, merge them into this entry to avoid
            // creating duplicate lookups for the same downstream schema.
            if (isAbstractType && !context.Unresolvable.IsEmpty)
            {
                var currentPath = context.BuildPath();
                var currentConditions = context.SnapshotConditions();
                MergeChildUnresolvableEntries(context, currentPath, currentConditions, unresolvableSelections);
            }

            var unresolvableSelectionSet = new SelectionSetNode(unresolvableSelections);
            context.Register(selectionSetNode, unresolvableSelectionSet);

            var selectionSet = new SelectionSet(
                context.GetId(selectionSetNode),
                unresolvableSelectionSet,
                type,
                context.BuildPath());
            context.Unresolvable = context.Unresolvable.Push(
                new ConditionedSelectionSet(selectionSet, context.SnapshotConditions()));
            unresolvableSelections = null;
        }

        resolvableSelections ??= [.. selectionSetNode.Selections];

        if (isAbstractType && !isInterfaceObjectContext && !resolvableSelections.Any(IsTypeNameSelection))
        {
            resolvableSelections = [
                new FieldNode(IntrospectionFieldNames.TypeName),
                ..resolvableSelections];
        }

        var result =
        (
            Resolvable:
                selectionSetNode.WithSelections(resolvableSelections),
            Unresolvable: unresolvableSelections is not null
                ? selectionSetNode.WithSelections(unresolvableSelections)
                : null
        );

        context.Register(selectionSetNode, result.Resolvable);
        if (result.Unresolvable is not null)
        {
            context.Register(selectionSetNode, result.Unresolvable);
        }

        return result;

        void CompleteSelection<T>(T original, T? resolvable, T? unresolvable, int index) where T : ISelectionNode
        {
            if (resolvableSelections is null
                && (unresolvable is not null || !ReferenceEquals(resolvable, original)))
            {
                resolvableSelections ??= [];

                for (var j = 0; j < index; j++)
                {
                    resolvableSelections.Add(selectionSetNode.Selections[j]);
                }
            }

            if (unresolvable is not null)
            {
                unresolvableSelections ??= [];
                unresolvableSelections.Add(unresolvable);
            }

            if (resolvable is null)
            {
                return;
            }

            resolvableSelections?.Add(resolvable);
        }

        static bool IsTypeNameSelection(ISelectionNode selection)
        {
            if (selection is FieldNode field)
            {
                return field.Name.Value.Equals(IntrospectionFieldNames.TypeName)
                    && field.Alias is null;
            }

            return false;
        }
    }

    private static FieldNode? GetProvidedField(FieldNode fieldNode, SelectionSetNode? providedSelectionSetNode)
    {
        return providedSelectionSetNode?.Selections
            .OfType<FieldNode>()
            .FirstOrDefault(t => t.Name.Value.Equals(fieldNode.Name.Value));
    }

    private SelectionSetNode? GetProvidedSelectionSet(
        ITypeDefinition type,
        SelectionSetNode? providedSelectionSetNode)
    {
        if (providedSelectionSetNode is null)
        {
            return null;
        }

        List<ISelectionNode>? flattened = null;
        var hasFragment = false;

        for (var i = 0; i < providedSelectionSetNode.Selections.Count; i++)
        {
            var selection = providedSelectionSetNode.Selections[i];

            if (selection is InlineFragmentNode fragment)
            {
                hasFragment = true;

                if (fragment.TypeCondition is null)
                {
                    flattened ??= CopyUpTo(providedSelectionSetNode.Selections, i);
                    flattened.AddRange(fragment.SelectionSet.Selections);
                    continue;
                }

                if (!schema.Types.TryGetType(
                    fragment.TypeCondition.Name.Value,
                    allowInaccessibleFields: true,
                    out var fragmentType))
                {
                    flattened ??= CopyUpTo(providedSelectionSetNode.Selections, i);
                    continue;
                }

                if (fragmentType.IsAssignableFrom(type))
                {
                    flattened ??= CopyUpTo(providedSelectionSetNode.Selections, i);
                    flattened.AddRange(fragment.SelectionSet.Selections);
                }
                else if (type.IsAssignableFrom(fragmentType))
                {
                    flattened ??= CopyUpTo(providedSelectionSetNode.Selections, i);
                    flattened.Add(fragment);
                }
                else
                {
                    flattened ??= CopyUpTo(providedSelectionSetNode.Selections, i);
                }
            }
            else
            {
                flattened?.Add(selection);
            }
        }

        if (!hasFragment)
        {
            return providedSelectionSetNode;
        }

        return flattened is null
            ? providedSelectionSetNode
            : new SelectionSetNode(flattened);
    }

    private static List<ISelectionNode> CopyUpTo(IReadOnlyList<ISelectionNode> selections, int exclusiveEnd)
    {
        var copy = new List<ISelectionNode>(selections.Count);
        for (var j = 0; j < exclusiveEnd; j++)
        {
            copy.Add(selections[j]);
        }
        return copy;
    }

    /// <summary>
    /// Merges child unresolvable entries from inline fragments back into the parent's
    /// unresolvable selections. This prevents duplicate lookups when both interface-level
    /// fields and type-refinement fields target the same downstream schema.
    /// </summary>
    private static void MergeChildUnresolvableEntries(
        Context context,
        SelectionPath currentPath,
        ExecutionNodeCondition[] currentConditions,
        List<ISelectionNode> unresolvableSelections)
    {
        List<ConditionedSelectionSet>? kept = null;
        var anyMerged = false;

        foreach (var entry in context.Unresolvable)
        {
            var entryPath = entry.SelectionSet.Path;

            // A child entry has exactly one more segment than the current path,
            // and that extra segment is an InlineFragment. The child's conditions must
            // start with the parent's conditions (prefix check), because the Unresolvable
            // stack is shared across sibling fragments and may contain entries from
            // unconditional siblings that must not inherit the parent's conditions.
            if (entryPath.Length == currentPath.Length + 1
                && entryPath[entryPath.Length - 1].Kind == SelectionPathSegmentKind.InlineFragment
                && currentPath.IsParentOfOrSame(entryPath)
                && IsConditionPrefix(currentConditions, entry.Conditions))
            {
                var typeName = entryPath[entryPath.Length - 1].Name;
                var selectionSet = WrapInExtraConditions(
                    context,
                    entry.SelectionSet.Node,
                    entry.Conditions,
                    currentConditions.Length);

                unresolvableSelections.Add(new InlineFragmentNode(
                    null,
                    new NamedTypeNode(typeName),
                    [],
                    selectionSet));
                anyMerged = true;
            }
            else
            {
                kept ??= [];
                kept.Add(entry);
            }
        }

        if (anyMerged)
        {
            // Rebuild the stack in reverse so the original ordering is preserved,
            // since ImmutableStack enumeration is LIFO.
            var stack = ImmutableStack<ConditionedSelectionSet>.Empty;
            if (kept is not null)
            {
                for (var i = kept.Count - 1; i >= 0; i--)
                {
                    stack = stack.Push(kept[i]);
                }
            }

            context.Unresolvable = stack;
        }
    }

    /// <summary>
    /// Checks whether <paramref name="prefix"/> is a prefix of <paramref name="conditions"/>.
    /// Conditions accumulate as the partitioner recurses deeper, so a child entry's conditions
    /// always start with the parent's conditions followed by any additional ones. However,
    /// the Unresolvable stack is shared across sibling fragments, so entries from unconditional
    /// siblings may have fewer conditions than the current parent scope.
    /// </summary>
    private static bool IsConditionPrefix(
        ExecutionNodeCondition[] prefix,
        ExecutionNodeCondition[] conditions)
    {
        if (conditions.Length < prefix.Length)
        {
            return false;
        }

        for (var i = 0; i < prefix.Length; i++)
        {
            if (!ReferenceEquals(prefix[i], conditions[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Wraps a selection set in inline fragments for each extra condition directive
    /// beyond the parent's conditions. This preserves the conditional semantics
    /// within the merged selection set rather than as node-level conditions.
    /// </summary>
    private static SelectionSetNode WrapInExtraConditions(
        Context context,
        SelectionSetNode selectionSet,
        ExecutionNodeCondition[] conditions,
        int startIndex)
    {
        for (var i = conditions.Length - 1; i >= startIndex; i--)
        {
            selectionSet = new SelectionSetNode([
                new InlineFragmentNode(
                    null,
                    null,
                    [conditions[i].Directive!],
                    selectionSet)
            ]);
            context.SelectionSetIndexBuilder.Register(selectionSet);
        }

        return selectionSet;
    }

    private (FieldNode?, FieldNode?) RewriteFieldNode(
        Context context,
        FusionComplexTypeDefinition complexType,
        FieldNode fieldNode,
        FieldNode? providedFieldNode,
        ProvidedCoverage coverage,
        ImmutableHashSet<string>? providerSchemas,
        SelectionSetNode? entryKeyCoverage)
    {
        var field = complexType.Fields.GetField(fieldNode.Name.Value, allowInaccessibleFields: true);
        field.Sources.TryGetMember(context.SchemaName, out var source);

        var entryKeyCoverageField =
            entryKeyCoverage is not null && source is { IsSourceExternal: true }
                ? FindEntryKeyCoverageField(entryKeyCoverage, fieldNode.Name.Value)
                : null;

        // With complete coverage (an event stream message shape), the provided set is all the
        // data we already have here, so a field is only resolvable when the set covers it.
        // Native ownership is ignored, which spills selections the message does not carry.
        // With partial coverage (a @provides scope), the provided set only adds fields, so an
        // uncovered field falls back to native ownership and a non-external source resolves it.
        // A sourceExternal field (an Apollo @external key field promoted by composition) at a
        // lookup entry root can only echo the representation the lookup was entered with, so
        // under an active entry-key scope it additionally needs the key to cover it.
        var isResolvable = providedFieldNode is not null
            || (coverage is ProvidedCoverage.Partial
                && source is { IsExternal: false }
                && (!context.TreatSourceExternalAsUnresolvable
                    || !source.IsSourceExternal)
                && (entryKeyCoverage is null
                    || !source.IsSourceExternal
                    || entryKeyCoverageField is not null));

        if (!isResolvable)
        {
            return (null, fieldNode);
        }

        FusionObjectTypeDefinition? narrowedSourceType = null;

        if (source?.SourceTypeName is { } narrowedTypeName
            && field.Type.NamedType().IsAbstractType())
        {
            if (!schema.Types.TryGetType(
                narrowedTypeName,
                allowInaccessibleFields: true,
                out var narrowedType))
            {
                throw new InvalidOperationException(
                    $"The narrowed source type '{narrowedTypeName}' for field "
                    + $"'{complexType.Name}.{field.Name}' in source schema '{context.SchemaName}' "
                    + "does not exist in the composite schema.");
            }

            // An @interfaceObject stand-in narrows to the interface itself and covers every possible
            // type through its single opaque source, so there is no per-concrete coverage to check
            // and nothing to spill. The concrete __typename is recovered through the covering
            // interface lookup on a concrete-aware schema.
            var isInterfaceObjectNarrowing =
                narrowedType is FusionInterfaceTypeDefinition narrowedInterface
                && narrowedInterface.Sources.TryGetMember(context.SchemaName, out var standInSource)
                && standInSource.IsInterfaceObject;

            if (!isInterfaceObjectNarrowing)
            {
                if (narrowedType is not FusionObjectTypeDefinition narrowedObject)
                {
                    throw new NotSupportedException(
                        $"Supertype narrowing of field '{complexType.Name}.{field.Name}' in source schema "
                        + $"'{context.SchemaName}' to the abstract type '{narrowedTypeName}' "
                        + "is not yet supported. Only narrowing to a concrete object type is currently supported.");
                }

                narrowedSourceType = narrowedObject;

                var coverageSelectionSet = GetCoverageSelectionSet(context.SelectionSetIndex, fieldNode.SelectionSet);
                var fieldNodeForSpill = coverageSelectionSet is not null
                    && !ReferenceEquals(coverageSelectionSet, fieldNode.SelectionSet)
                        ? fieldNode.WithSelectionSet(coverageSelectionSet)
                        : fieldNode;

                if (!narrowedObject.Sources.TryGetMember(context.SchemaName, out var narrowedObjectSource))
                {
                    throw new InvalidOperationException(
                        $"The narrowed source type '{narrowedTypeName}' for field "
                        + $"'{complexType.Name}.{field.Name}' is not declared in source schema "
                        + $"'{context.SchemaName}'.");
                }

                foreach (var typeCondition in GetTopLevelTypeConditions(coverageSelectionSet))
                {
                    var conditionName = typeCondition.Name.Value;
                    var covered =
                        string.Equals(conditionName, narrowedTypeName, StringComparison.Ordinal)
                        || narrowedObjectSource.Implements.Contains(conditionName)
                        || narrowedObjectSource.MemberOf.Contains(conditionName);

                    if (!covered)
                    {
                        return (null, fieldNodeForSpill);
                    }
                }
            }
        }

        if (providedFieldNode is null && source?.Requirements is not null)
        {
            context.FieldsWithRequirements =
                context.FieldsWithRequirements.Push(
                    new ConditionedFieldSelection(
                        new FieldSelection(
                            context.GetId((SelectionSetNode)context.Nodes.Peek()),
                            fieldNode,
                            field,
                            context.BuildPath()),
                        context.SnapshotConditions()));
            return (null, null);
        }

        var selectionSet = fieldNode.SelectionSet;

        if (selectionSet is not null)
        {
            ImmutableHashSet<string>? childProviderSchemas = null;
            ImmutableHashSet<string>? allowedRuntimeTypes = null;

            if (providerSchemas is not null)
            {
                childProviderSchemas = ResolveViableProviderSchemas(
                    context,
                    complexType,
                    field,
                    providedFieldNode,
                    providerSchemas);

                if (field.Type.NamedType().IsAbstractType()
                    && childProviderSchemas.Count > 1)
                {
                    allowedRuntimeTypes = ResolveCommonRuntimeTypes(
                        field,
                        childProviderSchemas);
                }
            }

            // A field this schema resolves natively (or through @provides) legitimizes nested
            // echo underneath it, so the entry-key scope ends there. A covered sourceExternal
            // field narrows the scope to the matching key sub-selection instead.
            SelectionSetNode? childEntryKeyCoverage = null;

            if (entryKeyCoverage is not null
                && providedFieldNode is null
                && source is { IsSourceExternal: true })
            {
                childEntryKeyCoverage = entryKeyCoverageField?.SelectionSet ?? s_emptyEntryKeyCoverage;
            }

            context.Nodes.Push(fieldNode);

            var (resolvable, unresolvable) = RewriteSelectionSet(
                context,
                field.Type.AsTypeDefinition(),
                selectionSet,
                MergeProvidedSelectionSets(providedFieldNode?.SelectionSet, source?.Provides),
                // Complete coverage propagates only into a subtree the provided set covers (a
                // matched providedFieldNode). Uncovered fields revert to partial and fall back
                // to native resolvability. The set is the merged message and @provides shape, so
                // within an already complete event stream scope a field covered only by
                // @provides also stays complete (at worst an extra lookup).
                coverage is ProvidedCoverage.Complete && providedFieldNode is not null
                    ? ProvidedCoverage.Complete
                    : ProvidedCoverage.Partial,
                narrowedSourceType,
                childProviderSchemas,
                allowedRuntimeTypes,
                childEntryKeyCoverage);

            context.Nodes.Pop();

            if (!ReferenceEquals(resolvable, selectionSet))
            {
                return
                (
                    fieldNode.WithSelectionSet(resolvable),
                    unresolvable is null ? null : fieldNode.WithSelectionSet(unresolvable)
                );
            }
        }

        return (fieldNode, null);

        static SelectionSetNode? GetCoverageSelectionSet(
            ISelectionSetIndex index,
            SelectionSetNode? selectionSet)
        {
            if (selectionSet is null || !index.IsRegistered(selectionSet))
            {
                return selectionSet;
            }

            var selectionSetId = index.GetId(selectionSet);

            if (index.TryGetOriginalIdFromCloned(selectionSetId, out var originalId))
            {
                selectionSetId = originalId;
            }

            return index.TryGetSelectionSet(selectionSetId, out var original)
                ? original
                : selectionSet;
        }

        static IEnumerable<NamedTypeNode> GetTopLevelTypeConditions(SelectionSetNode? selectionSet)
        {
            if (selectionSet is null)
            {
                yield break;
            }

            foreach (var selection in selectionSet.Selections)
            {
                if (selection is InlineFragmentNode { TypeCondition: { } typeCondition })
                {
                    yield return typeCondition;
                }
                else if (selection is InlineFragmentNode conditionlessFragment)
                {
                    foreach (var nestedTypeCondition in GetTopLevelTypeConditions(
                        conditionlessFragment.SelectionSet))
                    {
                        yield return nestedTypeCondition;
                    }
                }
            }
        }
    }

    private static SelectionSetNode? MergeProvidedSelectionSets(
        SelectionSetNode? inherited,
        SelectionSetNode? fromSource)
    {
        if (inherited is null)
        {
            return fromSource;
        }

        if (fromSource is null)
        {
            return inherited;
        }

        var merged = new List<ISelectionNode>(inherited.Selections.Count + fromSource.Selections.Count);
        merged.AddRange(inherited.Selections);
        merged.AddRange(fromSource.Selections);
        return new SelectionSetNode(merged);
    }

    // Key selections carry no aliases, so matching is by field name, looking through
    // inline fragments on the coverage side.
    private static FieldNode? FindEntryKeyCoverageField(
        SelectionSetNode entryKeyCoverage,
        string fieldName)
    {
        foreach (var selection in entryKeyCoverage.Selections)
        {
            switch (selection)
            {
                case FieldNode field
                    when field.Name.Value.Equals(fieldName, StringComparison.Ordinal):
                    return field;

                case InlineFragmentNode fragment
                    when FindEntryKeyCoverageField(fragment.SelectionSet, fieldName) is { } nested:
                    return nested;
            }
        }

        return null;
    }

    private (InlineFragmentNode?, InlineFragmentNode?) RewriteFragmentNode(
        Context context,
        ITypeDefinition type,
        InlineFragmentNode inlineFragmentNode,
        SelectionSetNode? providedFieldNode,
        ProvidedCoverage coverage,
        FusionObjectTypeDefinition? narrowedSourceType,
        ImmutableHashSet<string>? providerSchemas,
        ImmutableHashSet<string>? allowedRuntimeTypes,
        SelectionSetNode? entryKeyCoverage)
    {
        var typeCondition = type;

        if (inlineFragmentNode.TypeCondition is not null)
        {
            typeCondition = schema.Types.GetType(
                inlineFragmentNode.TypeCondition.Name.Value,
                allowInaccessibleFields: true);

            // Abstract selections are cloned into concrete branches during planning. Once the
            // parent is concrete, discard sibling concrete fragments that can no longer apply.
            // Supertype fragments remain applicable because their possible types include the
            // concrete parent.
            if (type is FusionObjectTypeDefinition objectType
                && !typeCondition.IsPossibleType(objectType))
            {
                return (null, null);
            }
        }

        if (context.PruneUnprovidedAbstractBranches
            && inlineFragmentNode.TypeCondition is not null
            && providedFieldNode is not null
            && !CanMessageShapeProvideType(typeCondition, providedFieldNode))
        {
            return (null, null);
        }

        var typeConditionExistsInSource = typeCondition.ExistsInSchema(context.SchemaName);

        if (!typeConditionExistsInSource
            && IsInterfaceObjectPossibleType(type, typeCondition, context.SchemaName))
        {
            // In an @interfaceObject stand-in context the concrete type is opaque and not defined
            // in this schema, but the type condition still narrows a possible type of the
            // interface. Spill it so the covering interface lookup on a concrete-aware schema
            // recovers it, rather than dropping the selection.
            return (null, inlineFragmentNode);
        }

        if (inlineFragmentNode.TypeCondition is not null
            && TryGetSourceTypeExpansion(
                type,
                typeCondition,
                context.SchemaName,
                narrowedSourceType,
                allowedRuntimeTypes,
                out var possibleTypes))
        {
            return RewriteExpandedFragmentNode(
                context,
                inlineFragmentNode,
                possibleTypes,
                providedFieldNode,
                coverage,
                narrowedSourceType,
                providerSchemas,
                entryKeyCoverage);
        }

        if (!typeConditionExistsInSource)
        {
            return (null, null);
        }

        context.Nodes.Push(inlineFragmentNode);

        var (resolvable, unresolvable) =
            RewriteSelectionSet(
                context,
                typeCondition,
                inlineFragmentNode.SelectionSet,
                providedFieldNode,
                coverage,
                narrowedSourceType,
                providerSchemas,
                allowedRuntimeTypes,
                entryKeyCoverage);

        context.Nodes.Pop();

        if (resolvable is null)
        {
            return (null, inlineFragmentNode);
        }

        return
        (
            inlineFragmentNode.WithSelectionSet(resolvable),
            unresolvable is null ? null : inlineFragmentNode.WithSelectionSet(unresolvable)
        );
    }

    private (InlineFragmentNode?, InlineFragmentNode?) RewriteExpandedFragmentNode(
        Context context,
        InlineFragmentNode inlineFragmentNode,
        IReadOnlyList<FusionObjectTypeDefinition> possibleTypes,
        SelectionSetNode? providedFieldNode,
        ProvidedCoverage coverage,
        FusionObjectTypeDefinition? narrowedSourceType,
        ImmutableHashSet<string>? providerSchemas,
        SelectionSetNode? entryKeyCoverage)
    {
        if (possibleTypes.Count == 0)
        {
            return (null, null);
        }

        List<InlineFragmentNode>? resolvable = null;
        List<InlineFragmentNode>? unresolvable = null;

        context.Nodes.Push(inlineFragmentNode);

        foreach (var possibleType in possibleTypes)
        {
            var branchSelectionSet = context.CloneSelectionSet(inlineFragmentNode.SelectionSet);

            var concreteFragment = new InlineFragmentNode(
                inlineFragmentNode.Location,
                new NamedTypeNode(possibleType.Name),
                [],
                branchSelectionSet);

            context.Nodes.Push(concreteFragment);

            var unresolvableBefore = context.Unresolvable;

            var (resolvedSelectionSet, unresolvedSelectionSet) =
                RewriteSelectionSet(
                    context,
                    possibleType,
                    branchSelectionSet,
                    providedFieldNode,
                    coverage,
                    narrowedSourceType ?? possibleType,
                    providerSchemas,
                    entryKeyCoverage: entryKeyCoverage);

            context.Nodes.Pop();

            if (resolvedSelectionSet is { Selections.Count: 0 }
                && !ReferenceEquals(unresolvableBefore, context.Unresolvable))
            {
                resolvedSelectionSet = new SelectionSetNode([
                    new FieldNode(IntrospectionFieldNames.TypeName)]);
                context.Register(branchSelectionSet, resolvedSelectionSet);
            }

            if (resolvedSelectionSet is { Selections.Count: > 0 })
            {
                resolvable ??= [with(possibleTypes.Count)];
                resolvable.Add(concreteFragment.WithSelectionSet(resolvedSelectionSet));
            }

            if (unresolvedSelectionSet is { Selections.Count: > 0 })
            {
                unresolvable ??= [with(possibleTypes.Count)];
                unresolvable.Add(concreteFragment.WithSelectionSet(unresolvedSelectionSet));
            }
        }

        context.Nodes.Pop();

        return
        (
            WrapExpandedFragments(context, inlineFragmentNode, resolvable),
            WrapExpandedFragments(context, inlineFragmentNode, unresolvable)
        );
    }

    private static InlineFragmentNode? WrapExpandedFragments(
        Context context,
        InlineFragmentNode original,
        List<InlineFragmentNode>? fragments)
    {
        if (fragments is null)
        {
            return null;
        }

        if (fragments.Count == 1)
        {
            var fragment = fragments[0];
            return new InlineFragmentNode(
                original.Location,
                fragment.TypeCondition,
                original.Directives,
                fragment.SelectionSet);
        }

        var selectionSet = new SelectionSetNode(fragments);
        context.Register(original.SelectionSet, selectionSet);

        return new InlineFragmentNode(
            original.Location,
            null,
            original.Directives,
            selectionSet);
    }

    private bool TryGetSourceTypeExpansion(
        ITypeDefinition parentType,
        ITypeDefinition typeCondition,
        string schemaName,
        FusionObjectTypeDefinition? narrowedSourceType,
        ImmutableHashSet<string>? allowedRuntimeTypes,
        [NotNullWhen(true)] out IReadOnlyList<FusionObjectTypeDefinition>? possibleTypes)
    {
        if (narrowedSourceType is null
                && parentType is not FusionInterfaceTypeDefinition
                and not FusionUnionTypeDefinition
            || narrowedSourceType is null && !parentType.ExistsInSchema(schemaName)
            || parentType is FusionInterfaceTypeDefinition parentInterface
                && parentInterface.Sources.TryGetMember(schemaName, out var parentSource)
                && parentSource.IsInterfaceObject)
        {
            possibleTypes = null;
            return false;
        }

        var parentPossibleTypes = typeCondition is FusionObjectTypeDefinition concrete
            ? parentType.IsPossibleType(concrete) ? [concrete] : []
            : schema.GetPossibleTypes(parentType, includeInaccessible: true).AsSpan();

        if (allowedRuntimeTypes is not null)
        {
            var allowedTypes = new List<FusionObjectTypeDefinition>();

            foreach (var possibleType in parentPossibleTypes)
            {
                if (allowedRuntimeTypes.Contains(possibleType.Name)
                    && typeCondition.IsPossibleType(possibleType)
                    && (narrowedSourceType is null
                        || ReferenceEquals(narrowedSourceType, possibleType))
                    && IsPossibleTypeInSource(parentType, possibleType, schemaName))
                {
                    allowedTypes.Add(possibleType);
                }
            }

            possibleTypes = allowedTypes;
            return true;
        }

        if (narrowedSourceType is not null)
        {
            if (!parentType.IsPossibleType(narrowedSourceType)
                || !typeCondition.IsPossibleType(narrowedSourceType))
            {
                possibleTypes = Array.Empty<FusionObjectTypeDefinition>();
                return true;
            }

            if (IsPossibleTypeInSource(typeCondition, narrowedSourceType, schemaName))
            {
                possibleTypes = null;
                return false;
            }

            possibleTypes = new[] { narrowedSourceType };
            return true;
        }

        var matchingTypeCount = 0;
        var requiresExpansion = false;

        foreach (var possibleType in parentPossibleTypes)
        {
            if (!IsPossibleTypeInSource(parentType, possibleType, schemaName)
                || !typeCondition.IsPossibleType(possibleType))
            {
                continue;
            }

            matchingTypeCount++;

            if (!IsPossibleTypeInSource(typeCondition, possibleType, schemaName))
            {
                requiresExpansion = true;
            }
        }

        if (matchingTypeCount > 0 && !requiresExpansion)
        {
            possibleTypes = null;
            return false;
        }

        if (matchingTypeCount == 0)
        {
            possibleTypes = Array.Empty<FusionObjectTypeDefinition>();
            return true;
        }

        var expandedTypes = new List<FusionObjectTypeDefinition>(matchingTypeCount);

        foreach (var possibleType in parentPossibleTypes)
        {
            if (IsPossibleTypeInSource(parentType, possibleType, schemaName)
                && typeCondition.IsPossibleType(possibleType))
            {
                expandedTypes.Add(possibleType);
            }
        }

        possibleTypes = expandedTypes;
        return true;
    }

    private static bool IsPossibleTypeInSource(
        ITypeDefinition abstractType,
        FusionObjectTypeDefinition possibleType,
        string schemaName)
    {
        if (!possibleType.Sources.TryGetMember(schemaName, out var source))
        {
            return false;
        }

        return abstractType switch
        {
            FusionObjectTypeDefinition objectType => ReferenceEquals(objectType, possibleType),
            FusionInterfaceTypeDefinition interfaceType => source.Implements.Contains(interfaceType.Name),
            FusionUnionTypeDefinition unionType => source.MemberOf.Contains(unionType.Name),
            _ => false
        };
    }

    private ImmutableHashSet<string> ResolveViableProviderSchemas(
        Context context,
        FusionComplexTypeDefinition parentType,
        FusionOutputFieldDefinition field,
        FieldNode? providedFieldNode,
        ImmutableHashSet<string> providerSchemas)
    {
        if (providedFieldNode is not null)
        {
            return ImmutableHashSet.Create(StringComparer.Ordinal, context.SchemaName);
        }

        foreach (var providerSchema in providerSchemas)
        {
            if (!IsApolloFederationSchema(providerSchema))
            {
                return ImmutableHashSet.Create(StringComparer.Ordinal, context.SchemaName);
            }
        }

        foreach (var source in field.Sources)
        {
            if (!source.IsExternal
                && !source.IsSourceExternal
                && !IsApolloFederationSchema(source.SchemaName))
            {
                return ImmutableHashSet.Create(StringComparer.Ordinal, context.SchemaName);
            }
        }

        var viableProviders = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        var isOperationRoot = ReferenceEquals(parentType, schema.QueryType)
            || ReferenceEquals(parentType, schema.MutationType)
            || ReferenceEquals(parentType, schema.SubscriptionType);

        foreach (var source in field.Sources)
        {
            if (source.IsExternal || source.IsSourceExternal)
            {
                continue;
            }

            var candidateSchema = source.SchemaName;
            if (isOperationRoot || providerSchemas.Contains(candidateSchema))
            {
                viableProviders.Add(candidateSchema);
                continue;
            }

            foreach (var providerSchema in providerSchemas)
            {
                if (schema.TryGetBestDirectLookup(
                    parentType,
                    providerSchema,
                    candidateSchema,
                    out _))
                {
                    viableProviders.Add(candidateSchema);
                    break;
                }
            }
        }

        return viableProviders.Count == 0
            ? ImmutableHashSet.Create(StringComparer.Ordinal, context.SchemaName)
            : viableProviders.ToImmutable();
    }

    private ImmutableHashSet<string>? ResolveCommonRuntimeTypes(
        FusionOutputFieldDefinition field,
        ImmutableHashSet<string> providerSchemas)
    {
        var fieldType = field.Type.AsTypeDefinition();
        HashSet<string>? commonRuntimeTypes = null;

        foreach (var providerSchema in providerSchemas.OrderBy(
            static name => name,
            StringComparer.Ordinal))
        {
            var source = field.Sources[providerSchema];
            var providerType = fieldType;

            if (source.SourceTypeName is { } sourceTypeName)
            {
                providerType = schema.Types.GetType(
                    sourceTypeName,
                    allowInaccessibleFields: true);
            }

            if (providerType is FusionInterfaceTypeDefinition interfaceType
                && interfaceType.Sources.TryGetMember(providerSchema, out var interfaceSource)
                && interfaceSource.IsInterfaceObject)
            {
                continue;
            }

            var providerRuntimeTypes = new HashSet<string>(StringComparer.Ordinal);

            if (providerType is FusionObjectTypeDefinition objectType)
            {
                providerRuntimeTypes.Add(objectType.Name);
            }
            else
            {
                foreach (var possibleType in schema.GetPossibleTypes(
                    providerType,
                    includeInaccessible: true))
                {
                    if (IsPossibleTypeInSource(providerType, possibleType, providerSchema))
                    {
                        providerRuntimeTypes.Add(possibleType.Name);
                    }
                }
            }

            if (commonRuntimeTypes is null)
            {
                commonRuntimeTypes = providerRuntimeTypes;
            }
            else
            {
                commonRuntimeTypes.IntersectWith(providerRuntimeTypes);
            }
        }

        return commonRuntimeTypes?.ToImmutableHashSet(StringComparer.Ordinal);
    }

    private bool IsApolloFederationSchema(string schemaName)
        => schema.GetSourceSchemaConnectorKind(schemaName)
            == ConnectorKindNames.ApolloFederation;

    private bool IsInterfaceObjectPossibleType(
        ITypeDefinition parentType,
        ITypeDefinition typeCondition,
        string schemaName)
    {
        return parentType is FusionInterfaceTypeDefinition interfaceType
            && interfaceType.Sources.TryGetMember(schemaName, out var source)
            && source.IsInterfaceObject
            && typeCondition is FusionObjectTypeDefinition
            && interfaceType.IsAssignableFrom(typeCondition);
    }

    private sealed class Context
    {
        public required string SchemaName { get; init; }

        public required SelectionPath RootPath { get; init; }

        public required ISelectionSetIndex SelectionSetIndex { get; set; } = null!;

        public bool PruneUnprovidedAbstractBranches { get; init; }

        public bool TreatSourceExternalAsUnresolvable { get; init; }

        [field: AllowNull, MaybeNull]
        public SelectionSetIndexBuilder SelectionSetIndexBuilder
        {
            get
            {
                if (field is null)
                {
                    field = SelectionSetIndex.ToBuilder();
                    SelectionSetIndex = field;
                }

                return field;
            }
        }

        public ImmutableStack<ConditionedSelectionSet> Unresolvable { get; set; } = [];

        public ImmutableStack<ConditionedFieldSelection> FieldsWithRequirements { get; set; } = [];

        public List<ISyntaxNode> Nodes { get; } = [];

        private List<ExecutionNodeCondition> ActiveConditions { get; } = [];

        public int PushConditions(ExecutionNodeCondition[]? conditions)
        {
            if (conditions is null || conditions.Length == 0)
            {
                return ActiveConditions.Count;
            }

            var savedCount = ActiveConditions.Count;
            ActiveConditions.AddRange(conditions);
            return savedCount;
        }

        public void PopConditions(int savedCount)
        {
            if (savedCount < ActiveConditions.Count)
            {
                ActiveConditions.RemoveRange(savedCount, ActiveConditions.Count - savedCount);
            }
        }

        public ExecutionNodeCondition[] SnapshotConditions()
        {
            return ActiveConditions.Count == 0
                ? []
                : ActiveConditions.ToArray();
        }

        public SelectionPath BuildPath()
        {
            var builder = SelectionPath.CreateBuilder(RootPath);

            foreach (var node in Nodes)
            {
                switch (node)
                {
                    case FieldNode fieldNode:
                        builder.AppendField(fieldNode.Alias?.Value ?? fieldNode.Name.Value);
                        break;

                    case InlineFragmentNode { TypeCondition: not null } inlineFragmentNode:
                        builder.AppendFragment(inlineFragmentNode.TypeCondition.Name.Value);
                        break;
                }
            }

            return builder.Build();
        }

        public uint GetId(SelectionSetNode selectionSetNode)
            => SelectionSetIndex.GetId(selectionSetNode);

        public void Register(SelectionSetNode original, SelectionSetNode branch)
        {
            if (ReferenceEquals(original, branch))
            {
                return;
            }

            if (SelectionSetIndex.IsRegistered(branch))
            {
                return;
            }

            SelectionSetIndexBuilder.Register(original, branch);
        }

        public SelectionSetNode CloneSelectionSet(SelectionSetNode original)
            => SelectionSetCloner.Clone(original, SelectionSetIndexBuilder);
    }

    private bool CanMessageShapeProvideType(
        ITypeDefinition typeCondition,
        SelectionSetNode providedSelectionSet)
    {
        var hasTypedShape = false;
        return HasApplicableType(typeCondition, providedSelectionSet, ref hasTypedShape) || !hasTypedShape;
    }

    private bool HasApplicableType(
        ITypeDefinition typeCondition,
        SelectionSetNode providedSelectionSet,
        ref bool hasTypedShape)
    {
        foreach (var selection in providedSelectionSet.Selections)
        {
            if (selection is not InlineFragmentNode fragment)
            {
                continue;
            }

            if (fragment.TypeCondition is null)
            {
                if (HasApplicableType(typeCondition, fragment.SelectionSet, ref hasTypedShape))
                {
                    return true;
                }

                continue;
            }

            if (!schema.Types.TryGetType(
                fragment.TypeCondition.Name.Value,
                allowInaccessibleFields: true,
                out var providedType))
            {
                continue;
            }

            hasTypedShape = true;

            if (typeCondition.IsAssignableFrom(providedType)
                || providedType.IsAssignableFrom(typeCondition))
            {
                return true;
            }
        }

        return false;
    }
}
