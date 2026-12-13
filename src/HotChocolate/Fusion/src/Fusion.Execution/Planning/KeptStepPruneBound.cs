using System.Numerics;
using HotChocolate.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// Bounds surviving work for a concrete query root with a flat selection of leaves and optional scalar siblings.
/// </summary>
internal sealed class KeptStepPruneBound
{
    private readonly string _rootSchema;
    private readonly string _rootField;
    private readonly SelectionPath _target;
    private readonly int _additionalRootOperations;
    private readonly Dictionary<string, ulong> _fields;
    private readonly Dictionary<string, int> _schemaIndices;
    private readonly ulong[] _coverage;
    private readonly ulong _requiredSchemas;
    private readonly ulong _allFields;

    private KeptStepPruneBound(
        string rootSchema,
        string rootField,
        SelectionPath target,
        int additionalRootOperations,
        Dictionary<string, ulong> fields,
        Dictionary<string, int> schemaIndices,
        ulong[] coverage,
        ulong requiredSchemas,
        ulong allFields)
    {
        _rootSchema = rootSchema;
        _rootField = rootField;
        _target = target;
        _additionalRootOperations = additionalRootOperations;
        _fields = fields;
        _schemaIndices = schemaIndices;
        _coverage = coverage;
        _requiredSchemas = requiredSchemas;
        _allFields = allFields;
    }

    public static KeptStepPruneBound? TryCreate(FusionSchemaDefinition schema, OperationDefinitionNode operation)
    {
        if (operation.Operation != OperationType.Query || operation.Directives.Count != 0)
        {
            return null;
        }

        FieldNode? root = null;
        FusionObjectTypeDefinition? entity = null;
        string? rootSchema = null;
        HashSet<string>? scalarSchemas = null;
        foreach (var selection in operation.SelectionSet.Selections)
        {
            if (selection is not FieldNode { Alias: null, Directives.Count: 0 } field
                || ViewerConvention.IsViewerFieldSelection(field)
                || !schema.QueryType.Fields.TryGetField(field.Name.Value, out var definition)
                || definition.Sources.Members is not [{ Requirements: null } source])
            {
                return null;
            }

            if (field.SelectionSet is null
                && field.Arguments.Count == 0
                && definition.Type.NamedType() is FusionScalarTypeDefinition or FusionEnumTypeDefinition)
            {
                (scalarSchemas ??= new(StringComparer.Ordinal)).Add(source.SchemaName);
            }
            else if (root is null
                && field.SelectionSet is { Selections.Count: > 0 and <= 64 }
                && definition.Type.NamedType() is FusionObjectTypeDefinition objectType)
            {
                root = field;
                entity = objectType;
                rootSchema = source.SchemaName;
            }
            else
            {
                return null;
            }
        }

        if (root?.SelectionSet is not { } leaves || entity is null || rootSchema is null)
        {
            return null;
        }

        // A scalar root fetch is distinct from entity lookups, even on a schema that serves both.
        // Siblings on the entity root schema can share the root fetch already in the cover.
        scalarSchemas?.Remove(rootSchema);

        var fields = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var schemaIndices = new Dictionary<string, int>(StringComparer.Ordinal) { [rootSchema] = 0 };
        Span<ulong> coverage = stackalloc ulong[64];
        coverage.Clear();
        var allFields = 0UL;
        var requiredSchemas = 1UL;
        foreach (var selection in leaves.Selections)
        {
            if (selection is not FieldNode { Alias: null, Arguments.Count: 0, Directives.Count: 0, SelectionSet: null } leaf
                || !entity.Fields.TryGetField(leaf.Name.Value, out var field)
                || field.Sources.Members.IsEmpty
                || field.Sources.Members.Any(source => source.Requirements is not null)
                || !fields.TryAdd(leaf.Name.Value, 1UL << fields.Count))
            {
                return null;
            }

            var bit = fields[leaf.Name.Value];
            allFields |= bit;
            foreach (var source in field.Sources.Members)
            {
                if (!schemaIndices.TryGetValue(source.SchemaName, out var index))
                {
                    index = schemaIndices.Count;
                    if (index == coverage.Length)
                    {
                        return null;
                    }

                    schemaIndices.Add(source.SchemaName, index);
                }

                coverage[index] |= bit;
                if (field.Sources.Members.Length == 1)
                {
                    requiredSchemas |= 1UL << index;
                }
            }
        }

        if (schemaIndices.Count == 1 || HasProvides(schema))
        {
            return null;
        }

        return new KeptStepPruneBound(
            rootSchema, root.Name.Value, SelectionPath.Root.AppendField(root.Name.Value),
            scalarSchemas?.Count ?? 0, fields, schemaIndices, coverage[..schemaIndices.Count].ToArray(), requiredSchemas, allFields);
    }

    public double Estimate(PlanNode node)
    {
        // Only use the stronger estimate after a data-bearing root is present.
        if (FindDataBearingRoot(node) is not { } root)
        {
            return double.NegativeInfinity;
        }

        var requiredSchemas = _requiredSchemas;
        var depth = 1;
        foreach (var planStep in node.Steps)
        {
            if (planStep is not OperationPlanStep { Lookup: { } lookup, SchemaName: { } schema } step
                || !step.Target.Equals(_target)
                || !_schemaIndices.TryGetValue(schema, out var schemaIndex)
                || step.Definition.SelectionSet.Selections is not [FieldNode { SelectionSet: { } selectionSet }]
                || !HasRequestedNonKeyLeaf(selectionSet, lookup.Requirements, _coverage[schemaIndex]))
            {
                continue;
            }

            requiredSchemas |= 1UL << schemaIndex;
            // Merges preserve incoming dependencies. The two schemas cannot merge together.
            if (schemaIndex != 0 && root.Dependents.Contains(step.Id))
            {
                depth = 2;
            }
        }

        // Give each required schema credit for every field it could serve, regardless of
        // whether it serves it in this candidate. Each other schema covers at most maxCover.
        var uncovered = _allFields;
        for (var bits = requiredSchemas; bits != 0; bits &= bits - 1)
        {
            uncovered &= ~_coverage[BitOperations.TrailingZeroCount(bits)];
        }

        var operations = BitOperations.PopCount(requiredSchemas) + _additionalRootOperations;
        if (uncovered != 0)
        {
            var maxCover = 1;
            foreach (var cover in _coverage)
            {
                maxCover = Math.Max(maxCover, BitOperations.PopCount(cover & uncovered));
            }

            operations += 1 + (BitOperations.PopCount(uncovered) - 1) / maxCover;
        }

        return (depth * node.Options.DepthWeight) + (operations * node.Options.OperationWeight);
    }

    private OperationPlanStep? FindDataBearingRoot(PlanNode node)
    {
        foreach (var planStep in node.Steps)
        {
            if (planStep is not OperationPlanStep { Lookup: null, Target.IsRoot: true } step
                || step.SchemaName != _rootSchema)
            {
                continue;
            }

            foreach (var selection in step.Definition.SelectionSet.Selections)
            {
                if (selection is FieldNode { Alias: null, SelectionSet: { } rootSelection } field
                    && field.Name.Value == _rootField
                    && HasRequestedNonKeyLeaf(rootSelection, key: null, _coverage[0]))
                {
                    return step;
                }
            }
        }

        return null;
    }

    private bool HasRequestedNonKeyLeaf(SelectionSetNode selections, SelectionSetNode? key, ulong coverage)
    {
        // Only simple keys prove that a selected leaf cannot be removed as a key echo.
        var keyFields = 0UL;
        if (key is not null)
        {
            foreach (var selection in key.Selections)
            {
                if (selection is not FieldNode { Alias: null, SelectionSet: null } field)
                {
                    return false;
                }

                keyFields |= _fields.GetValueOrDefault(field.Name.Value);
            }
        }

        coverage &= ~keyFields;

        foreach (var selection in selections.Selections)
        {
            if (selection is FieldNode { Alias: null, Arguments.Count: 0, Directives.Count: 0, SelectionSet: null } leaf
                && _fields.TryGetValue(leaf.Name.Value, out var bit)
                && (coverage & bit) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasProvides(FusionSchemaDefinition schema)
        => schema.Types.AsEnumerable(allowInaccessibleFields: true)
            .OfType<FusionComplexTypeDefinition>()
            .SelectMany(type => type.Fields.AsEnumerable(allowInaccessibleFields: true))
            .Any(field => field.Sources.Members.Any(source => source.Provides is not null));
}
