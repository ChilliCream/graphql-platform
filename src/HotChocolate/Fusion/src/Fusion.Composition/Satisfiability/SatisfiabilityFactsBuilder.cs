using HotChocolate.Fusion.Extensions;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Satisfiability;

internal sealed class SatisfiabilityFactsBuilder
{
    private readonly MutableSchemaDefinition _schema;
    private readonly FusionLookupDirectiveCache _lookupCache;
    private readonly FieldOptionCache _fieldOptions;
    private readonly HashSet<ReachablePositionKey> _reachablePositions = [];
    private readonly HashSet<SatisfiabilityFacts.FieldResolvableFactKey> _fieldResolvableFacts = [];
    private readonly HashSet<SatisfiabilityFacts.CanTransitionFactKey> _canTransitionFacts = [];
    private readonly HashSet<SatisfiabilityFacts.FieldAccessibleFactKey> _fieldAccessibleFacts = [];
    private readonly HashSet<ExpandedFieldAccessKey> _expandedFieldAccesses = [];
    private readonly Dictionary<MutableObjectTypeDefinition, string[]> _candidateTargetsByType = [];

    /// <summary>
    /// Initializes a new instance of <see cref="SatisfiabilityFactsBuilder"/>.
    /// </summary>
    /// <param name="schema">The merged schema whose satisfiability facts are computed.</param>
    /// <param name="lookupCache">The lookup directive cache for the merged schema.</param>
    /// <param name="fieldOptions">The field option cache for the merged schema.</param>
    public SatisfiabilityFactsBuilder(
        MutableSchemaDefinition schema,
        FusionLookupDirectiveCache lookupCache,
        FieldOptionCache fieldOptions)
    {
        _schema = schema;
        _lookupCache = lookupCache;
        _fieldOptions = fieldOptions;
    }

    /// <summary>
    /// Builds the least fixpoint satisfiability fact table.
    /// </summary>
    /// <returns>The computed satisfiability facts.</returns>
    public SatisfiabilityFacts Build()
    {
        SeedRootPositions();

        var changed = true;

        while (changed)
        {
            changed = false;
            var positions = _reachablePositions.ToArray();
            var reachedTypes = new HashSet<MutableObjectTypeDefinition>();

            foreach (var position in positions)
            {
                if (reachedTypes.Add(position.Type))
                {
                    changed |= DeriveResolvableFields(position.Type);
                }
            }

            foreach (var position in positions)
            {
                changed |= DeriveTransitions(position.Type, position.FromSchema);
            }

            foreach (var position in positions)
            {
                changed |= DeriveAccessibleFields(position.Type, position.FromSchema);
            }
        }

        return new SatisfiabilityFacts(_canTransitionFacts, _fieldAccessibleFacts, _fieldResolvableFacts);
    }

    private bool DeriveResolvableFields(MutableObjectTypeDefinition type)
    {
        var changed = false;

        foreach (var field in type.Fields)
        {
            if (field.HasFusionInaccessibleDirective())
            {
                continue;
            }

            foreach (var schemaName in field.GetSchemaNames())
            {
                // A field whose requirement reads a context is never a candidate owner of a lookup input
                // or of another requirement.
                if (field.IsPartial(schemaName) || !_fieldOptions.GetContextNames(field, schemaName).IsEmpty)
                {
                    continue;
                }

                var requirements = field.GetFusionRequiresRequirements(schemaName);

                if (requirements is not null
                    && (!CanResolveSelectionSet(
                            requirements,
                            type,
                            fromSchema: schemaName,
                            excludeSchema: schemaName,
                            SelectionSetResolutionMode.FieldRequire)
                        || !CanReenterSchema(type, schemaName)))
                {
                    continue;
                }

                changed |= _fieldResolvableFacts.Add(
                    new SatisfiabilityFacts.FieldResolvableFactKey(type, field, schemaName));
            }
        }

        return changed;
    }

    /// <summary>
    /// Determines whether <paramref name="schemaName"/> can be re-entered at <paramref name="type"/>
    /// once requirement data has been fetched from other schemas, that is the schema declares a
    /// lookup for the type whose key is resolvable while the type is held on the schema.
    /// </summary>
    private bool CanReenterSchema(MutableObjectTypeDefinition type, string schemaName)
    {
        if (_schema.IsRootOperationType(type))
        {
            return true;
        }

        foreach (var lookup in _lookupCache.GetPossibleFusionLookupDirectives(type, schemaName))
        {
            if (CanResolveSelectionSet(
                _lookupCache.GetLookupKey(lookup),
                type,
                fromSchema: schemaName,
                excludeSchema: null,
                SelectionSetResolutionMode.LookupKey))
            {
                return true;
            }
        }

        return false;
    }

    private bool DeriveTransitions(MutableObjectTypeDefinition type, string fromSchema)
    {
        var changed = false;

        // Only the schemas that declare a lookup for the type are transition targets; scanning those
        // instead of every source schema per round is the corpus-scale win. The per-target lookup
        // call keeps the schema-specific union-membership filtering.
        foreach (var targetSchema in GetCandidateTargetSchemas(type))
        {
            if (targetSchema == fromSchema
                || _canTransitionFacts.Contains(
                    new SatisfiabilityFacts.CanTransitionFactKey(type, targetSchema, fromSchema)))
            {
                continue;
            }

            foreach (var lookup in _lookupCache.GetPossibleFusionLookupDirectives(type, targetSchema))
            {
                var keySelectionSet = _lookupCache.GetLookupKey(lookup);

                if (!CanResolveSelectionSet(
                    keySelectionSet,
                    type,
                    fromSchema,
                    excludeSchema: targetSchema,
                    SelectionSetResolutionMode.LookupKey))
                {
                    continue;
                }

                if (_canTransitionFacts.Add(
                    new SatisfiabilityFacts.CanTransitionFactKey(type, targetSchema, fromSchema)))
                {
                    changed = true;
                    changed |= _reachablePositions.Add(new ReachablePositionKey(type, targetSchema));
                }

                break;
            }
        }

        return changed;
    }

    private string[] GetCandidateTargetSchemas(MutableObjectTypeDefinition type)
    {
        if (!_candidateTargetsByType.TryGetValue(type, out var targets))
        {
            var set = new HashSet<string>(StringComparer.Ordinal);

            foreach (var lookup in _lookupCache.GetPossibleFusionLookupDirectives(type))
            {
                set.Add((string)lookup.Arguments[WellKnownArgumentNames.Schema].Value!);
            }

            targets = [.. set];
            _candidateTargetsByType.Add(type, targets);
        }

        return targets;
    }

    private bool DeriveAccessibleFields(MutableObjectTypeDefinition type, string fromSchema)
    {
        var changed = false;

        foreach (var field in type.Fields)
        {
            if (field.HasFusionInaccessibleDirective())
            {
                continue;
            }

            foreach (var schemaName in field.GetSchemaNames())
            {
                if (!IsFieldAccessibleVia(type, field, schemaName, fromSchema))
                {
                    continue;
                }

                changed |= _fieldAccessibleFacts.Add(
                    new SatisfiabilityFacts.FieldAccessibleFactKey(type, field, fromSchema));
                changed |= AddReachableChildPositions(type, field, schemaName, fromSchema);
            }
        }

        return changed;
    }

    private bool IsFieldAccessibleVia(
        MutableObjectTypeDefinition type,
        MutableOutputFieldDefinition field,
        string sourceSchema,
        string fromSchema)
    {
        return _fieldResolvableFacts.Contains(
                new SatisfiabilityFacts.FieldResolvableFactKey(type, field, sourceSchema))
            && (sourceSchema == fromSchema
                || _canTransitionFacts.Contains(
                    new SatisfiabilityFacts.CanTransitionFactKey(type, sourceSchema, fromSchema)));
    }

    private bool AddReachableChildPositions(
        MutableObjectTypeDefinition type,
        MutableOutputFieldDefinition field,
        string schemaName,
        string fromSchema)
    {
        if (!_expandedFieldAccesses.Add(new ExpandedFieldAccessKey(type, field, schemaName, fromSchema)))
        {
            return false;
        }

        var fieldType = field.Type.AsTypeDefinition();

        if (fieldType.Kind is not TypeKind.Object and not TypeKind.Interface and not TypeKind.Union)
        {
            return false;
        }

        var changed = false;

        foreach (var possibleType in fieldType.GetPossibleTypes(schemaName, _schema))
        {
            changed |= _reachablePositions.Add(new ReachablePositionKey(possibleType, schemaName));
        }

        return changed;
    }

    private bool CanResolveSelectionSet(
        SelectionSetNode selectionSet,
        MutableObjectTypeDefinition contextType,
        string fromSchema,
        string? excludeSchema,
        SelectionSetResolutionMode mode)
    {
        foreach (var selection in selectionSet.Selections)
        {
            if (!CanResolveSelection(selection, contextType, fromSchema, excludeSchema, mode))
            {
                return false;
            }
        }

        return true;
    }

    private bool CanResolveSelection(
        ISelectionNode selection,
        MutableObjectTypeDefinition contextType,
        string fromSchema,
        string? excludeSchema,
        SelectionSetResolutionMode mode)
    {
        switch (selection)
        {
            case FieldNode fieldNode:
                return CanResolveFieldSelection(fieldNode, contextType, fromSchema, excludeSchema, mode);

            case InlineFragmentNode { TypeCondition: null } inlineFragmentNode:
                return CanResolveSelectionSet(
                    inlineFragmentNode.SelectionSet,
                    contextType,
                    fromSchema,
                    excludeSchema,
                    mode);

            case InlineFragmentNode inlineFragmentNode:
                var fragmentType = _schema.Types[inlineFragmentNode.TypeCondition.Name.Value];

                foreach (var possibleType in _schema.GetPossibleTypes(fragmentType))
                {
                    if (!CanResolveSelectionSet(
                        inlineFragmentNode.SelectionSet,
                        possibleType,
                        fromSchema,
                        excludeSchema,
                        mode))
                    {
                        return false;
                    }
                }

                return true;

            default:
                return true;
        }
    }

    private bool CanResolveFieldSelection(
        FieldNode fieldNode,
        MutableObjectTypeDefinition contextType,
        string fromSchema,
        string? excludeSchema,
        SelectionSetResolutionMode mode)
    {
        // The type name is available wherever the value holding it is, so it needs no schema. Like
        // any other leaf, it does not end a path on which the excluded schema resolved every field.
        if (fieldNode.Name.Value == WellKnownFieldNames.TypeName)
        {
            return mode != SelectionSetResolutionMode.FieldRequireBelowExcludedSchema;
        }

        if (!contextType.Fields.TryGetField(fieldNode.Name.Value, out var field))
        {
            return false;
        }

        // A field-level @require may resolve fields from the excluded schema as long as every path
        // takes a field from another schema, while a lookup key must avoid it at every level.
        var isPathExclusion = mode != SelectionSetResolutionMode.LookupKey;

        foreach (var schemaName in field.GetSchemaNames())
        {
            if ((schemaName == excludeSchema
                    && (!isPathExclusion || fieldNode.SelectionSet is null))
                || !IsFieldAccessibleVia(contextType, field, schemaName, fromSchema))
            {
                continue;
            }

            if (fieldNode.SelectionSet is null)
            {
                return true;
            }

            var childMode = isPathExclusion
                ? schemaName == excludeSchema
                    ? SelectionSetResolutionMode.FieldRequireBelowExcludedSchema
                    : SelectionSetResolutionMode.FieldRequire
                : mode;

            if (CanResolveChildSelectionSet(
                field,
                schemaName,
                fieldNode.SelectionSet,
                isPathExclusion && schemaName != excludeSchema ? null : excludeSchema,
                childMode))
            {
                return true;
            }
        }

        return false;
    }

    private bool CanResolveChildSelectionSet(
        MutableOutputFieldDefinition field,
        string schemaName,
        SelectionSetNode selectionSet,
        string? excludeSchema,
        SelectionSetResolutionMode mode)
    {
        var fieldType = field.Type.AsTypeDefinition();

        if (fieldType.Kind is not TypeKind.Object and not TypeKind.Interface and not TypeKind.Union)
        {
            return false;
        }

        foreach (var possibleType in fieldType.GetPossibleTypes(schemaName, _schema))
        {
            if (!CanResolveSelectionSet(selectionSet, possibleType, schemaName, excludeSchema, mode))
            {
                return false;
            }
        }

        return true;
    }

    private void SeedRootPositions()
    {
        SeedRootPosition(_schema.QueryType);
        SeedRootPosition(_schema.MutationType);
        SeedRootPosition(_schema.SubscriptionType);
    }

    private void SeedRootPosition(MutableObjectTypeDefinition? rootType)
    {
        if (rootType is null)
        {
            return;
        }

        foreach (var schemaName in GetTypeSchemaNames(rootType))
        {
            _reachablePositions.Add(new ReachablePositionKey(rootType, schemaName));
        }

        foreach (var field in rootType.Fields)
        {
            foreach (var schemaName in field.GetSchemaNames())
            {
                _reachablePositions.Add(new ReachablePositionKey(rootType, schemaName));
            }
        }
    }

    private static IEnumerable<string> GetTypeSchemaNames(IDirectivesProvider type)
    {
        foreach (var directive in type.Directives.AsEnumerable())
        {
            if (directive.Name == WellKnownDirectiveNames.FusionType)
            {
                yield return (string)directive.Arguments[WellKnownArgumentNames.Schema].Value!;
            }
        }
    }

    private enum SelectionSetResolutionMode
    {
        FieldRequire,

        /// <summary>
        /// A field-level requirement below fields that the excluded schema resolved.
        /// </summary>
        FieldRequireBelowExcludedSchema,
        LookupKey
    }

    private readonly record struct ReachablePositionKey(
        MutableObjectTypeDefinition Type,
        string FromSchema);

    private readonly record struct ExpandedFieldAccessKey(
        MutableObjectTypeDefinition Type,
        MutableOutputFieldDefinition Field,
        string SchemaName,
        string FromSchema);
}
