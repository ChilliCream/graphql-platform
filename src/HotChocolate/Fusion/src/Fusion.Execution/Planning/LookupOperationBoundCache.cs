using System.Runtime.CompilerServices;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

internal sealed class LookupOperationBoundCache(FusionSchemaDefinition schema)
{
    private readonly ConditionalWeakTable<SelectionSet, StrongBox<int>> _shallowCounts = [];
    private readonly ConditionalWeakTable<SelectionSet, StrongBox<int>> _nestedCounts = [];

    public int GetMinimumOperationCount(SelectionSet selectionSet, bool includeNested)
    {
        if (selectionSet.Type is not FusionObjectTypeDefinition)
        {
            return 1;
        }

        if (!includeNested && selectionSet.Selections.Count < 2)
        {
            return 1;
        }

        if (includeNested)
        {
            return _nestedCounts.GetValue(selectionSet, ComputeNestedMinimumOperationCount).Value;
        }

        return _shallowCounts.GetValue(selectionSet, ComputeShallowMinimumOperationCount).Value;
    }

    private StrongBox<int> ComputeShallowMinimumOperationCount(SelectionSet selectionSet)
        => new(ComputeMinimumOperationCount(selectionSet, includeNested: false));

    private StrongBox<int> ComputeNestedMinimumOperationCount(SelectionSet selectionSet)
        => new(ComputeMinimumOperationCount(selectionSet, includeNested: true));

    private int ComputeMinimumOperationCount(SelectionSet selectionSet, bool includeNested)
    {
        var type = (FusionObjectTypeDefinition)selectionSet.Type;
        var resolutions = new List<FieldResolutionInfo>(selectionSet.Selections.Count);
        CollectResolutions(type, selectionSet.Selections, includeNested, resolutions);

        if (resolutions.Count < 2)
        {
            return 1;
        }

        var fieldsPerSchema = new Dictionary<string, int>(StringComparer.Ordinal);
        var maxCover = 0;

        foreach (var resolution in resolutions)
        {
            foreach (var schemaName in resolution.Schemas)
            {
                var covered = fieldsPerSchema.GetValueOrDefault(schemaName) + 1;
                fieldsPerSchema[schemaName] = covered;
                maxCover = Math.Max(maxCover, covered);
            }
        }

        var usedSchemas = new HashSet<string>(StringComparer.Ordinal);
        var packingBound = 0;

        foreach (var resolution in resolutions)
        {
            if (resolution.Schemas.Length == 1 && usedSchemas.Add(resolution.Schemas[0]))
            {
                packingBound++;
            }
        }

        foreach (var resolution in resolutions)
        {
            if (resolution.Schemas.Length == 2
                && !usedSchemas.Contains(resolution.Schemas[0])
                && !usedSchemas.Contains(resolution.Schemas[1]))
            {
                usedSchemas.Add(resolution.Schemas[0]);
                usedSchemas.Add(resolution.Schemas[1]);
                packingBound++;
            }
        }

        foreach (var resolution in resolutions)
        {
            if (resolution.Schemas.Length < 3)
            {
                continue;
            }

            var disjoint = true;

            foreach (var schemaName in resolution.Schemas)
            {
                if (usedSchemas.Contains(schemaName))
                {
                    disjoint = false;
                    break;
                }
            }

            if (disjoint)
            {
                foreach (var schemaName in resolution.Schemas)
                {
                    usedSchemas.Add(schemaName);
                }

                packingBound++;
            }
        }

        var setCoverBound = maxCover == 0 ? 1 : 1 + ((resolutions.Count - 1) / maxCover);
        return Math.Max(1, Math.Max(packingBound, setCoverBound));
    }

    private void CollectResolutions(
        FusionObjectTypeDefinition type,
        IReadOnlyList<ISelectionNode> selections,
        bool includeNested,
        List<FieldResolutionInfo> resolutions)
    {
        foreach (var selection in selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    var fieldName = field.Name.Value;

                    if (fieldName.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (fieldName.Equals("node", StringComparison.Ordinal)
                        && ReferenceEquals(type, schema.QueryType))
                    {
                        continue;
                    }

                    if (schema.IsFieldProvided(type, fieldName))
                    {
                        continue;
                    }

                    if (schema.TryGetFieldResolution(type, fieldName, out var resolution)
                        && !resolution.Schemas.IsEmpty)
                    {
                        resolutions.Add(resolution);
                    }

                    if (includeNested
                        && field.SelectionSet is { } childSelectionSet
                        && type.Fields.TryGetField(fieldName, allowInaccessibleFields: true, out var fieldDef)
                        && fieldDef.Type.AsTypeDefinition() is FusionObjectTypeDefinition childType)
                    {
                        CollectResolutions(childType, childSelectionSet.Selections, includeNested: true, resolutions);
                    }

                    break;

                case InlineFragmentNode { Directives.Count: 0 } fragment:
                    if (fragment.TypeCondition is not { } typeCondition
                        || typeCondition.Name.Value.Equals(type.Name, StringComparison.Ordinal)
                        || type.Implements.ContainsName(typeCondition.Name.Value))
                    {
                        CollectResolutions(type, fragment.SelectionSet.Selections, includeNested, resolutions);
                    }

                    break;
            }
        }
    }
}
