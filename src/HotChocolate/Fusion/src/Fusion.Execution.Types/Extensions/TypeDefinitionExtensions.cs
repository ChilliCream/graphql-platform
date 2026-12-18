using HotChocolate.Types;

namespace HotChocolate.Fusion.Types;

internal static class TypeDefinitionExtensions
{
    public static bool IsSharedValueType(this ITypeDefinition type)
        => type is FusionComplexTypeDefinition { IsValueType: true }
            or FusionUnionTypeDefinition { IsValueType: true };

    /// <summary>
    /// A field can merge contributions from multiple sources when its return type is a
    /// shared value type, or when it has more than one provider and at least one of them
    /// cannot reach the returned type by lookup.
    /// </summary>
    public static bool CanMergeFieldResults(this ITypeDefinition type, IOutputFieldDefinition field)
    {
        if (type.IsSharedValueType())
        {
            return true;
        }

        if (type is not FusionComplexTypeDefinition { IsSharedType: true } complexType
            || field is not FusionOutputFieldDefinition { Sources.Count: > 1 } fusionField)
        {
            return false;
        }

        var providers = 0;
        var hasProviderWithoutLookup = false;

        foreach (var source in fusionField.Sources.Members)
        {
            if (source.IsExternal || source.IsSourceExternal)
            {
                continue;
            }

            providers++;
            hasProviderWithoutLookup |= !HasLookup(complexType, source.SchemaName);

            if (providers > 1 && hasProviderWithoutLookup)
            {
                return true;
            }
        }

        return false;

        static bool HasLookup(FusionComplexTypeDefinition type, string schema)
        {
            foreach (var lookup in type.PossibleLookups)
            {
                if (lookup.SchemaName == schema)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Gets whether any possible runtime type of the field can merge results.
    /// </summary>
    public static bool CanMergePossibleTypeResults(
        this ITypeDefinition type,
        IOutputFieldDefinition field,
        FusionSchemaDefinition schema)
    {
        if (type.IsAbstractType())
        {
            foreach (var possibleType in schema.GetPossibleTypes(type, includeInaccessible: true))
            {
                if (possibleType.CanMergeFieldResults(field))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool ExistsInSchema(this ITypeDefinition type, string schemaName)
    {
        return type switch
        {
            FusionObjectTypeDefinition objectType => objectType.Sources.ContainsSchema(schemaName),
            FusionInterfaceTypeDefinition interfaceType => interfaceType.Sources.ContainsSchema(schemaName),
            FusionUnionTypeDefinition unionType => unionType.Sources.ContainsSchema(schemaName),
            _ => false
        };
    }
}
