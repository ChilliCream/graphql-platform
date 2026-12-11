using System.Runtime.CompilerServices;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

internal sealed class LookupOperationBoundCache(FusionSchemaDefinition schema)
{
    private readonly ConditionalWeakTable<SelectionSet, StrongBox<int>> _counts = new();
    private bool? _hasProvides;

    public int GetMinimumOperationCount(SelectionSet selectionSet)
    {
        if (selectionSet.Selections.Count < 2 || selectionSet.Type is not FusionObjectTypeDefinition)
        {
            return 1;
        }

        return _counts.GetValue(selectionSet, ComputeMinimumOperationCount).Value;
    }

    private StrongBox<int> ComputeMinimumOperationCount(SelectionSet selectionSet)
    {
        // A lookup through an ancestor can get fields from its @provides scope.
        _hasProvides ??= schema.Types.AsEnumerable(allowInaccessibleFields: true)
            .OfType<FusionComplexTypeDefinition>()
            .SelectMany(type => type.Fields.AsEnumerable(allowInaccessibleFields: true))
            .Any(field => field.Sources.Members.Any(source => source.Provides is not null));

        if (_hasProvides.Value)
        {
            return new StrongBox<int>(1);
        }

        var type = (FusionObjectTypeDefinition)selectionSet.Type;
        var forcedSchemas = new HashSet<string>(StringComparer.Ordinal);
        var fieldsPerSchema = new Dictionary<string, int>(StringComparer.Ordinal);
        var fieldCount = 0;
        var maxCover = 0;

        foreach (var selection in selectionSet.Selections)
        {
            if (selection is not FieldNode field
                || field.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal)
                || !schema.TryGetFieldResolution(type, field.Name.Value, out var resolution)
                || resolution.Schemas.IsEmpty)
            {
                continue;
            }

            fieldCount++;
            if (resolution.Schemas.Length == 1)
            {
                forcedSchemas.Add(resolution.Schemas[0]);
            }

            foreach (var schemaName in resolution.Schemas)
            {
                var covered = fieldsPerSchema.GetValueOrDefault(schemaName) + 1;
                fieldsPerSchema[schemaName] = covered;
                maxCover = Math.Max(maxCover, covered);
            }
        }

        var setCoverBound = maxCover == 0 ? 1 : 1 + ((fieldCount - 1) / maxCover);
        return new StrongBox<int>(Math.Max(forcedSchemas.Count, setCoverBound));
    }
}
