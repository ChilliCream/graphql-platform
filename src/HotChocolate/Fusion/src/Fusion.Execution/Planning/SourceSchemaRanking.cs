using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

internal static class SourceSchemaRanking
{
    public static IEnumerable<(string SchemaName, double Cost)> GetPossibleSchemas(
        this FusionSchemaDefinition compositeSchema,
        SelectionSet selectionSet,
        IEnumerable<string>? additionalCandidateSchemas = null)
    {
        ArgumentNullException.ThrowIfNull(compositeSchema);
        ArgumentNullException.ThrowIfNull(selectionSet);

        var candidateSchemas = new HashSet<string>(StringComparer.Ordinal);
        var fieldResolutions = new List<FieldResolutionInfo>(selectionSet.Selections.Count);

        CollectCandidateSchemas(
            compositeSchema,
            selectionSet.Type,
            selectionSet.Selections,
            candidateSchemas,
            opaqueSchemas: null);

        if (additionalCandidateSchemas is not null)
        {
            candidateSchemas.UnionWith(additionalCandidateSchemas);
        }

        CollectFieldResolutions(
            compositeSchema,
            selectionSet.Type,
            selectionSet.Selections,
            fieldResolutions);

        if (candidateSchemas.Count == 0)
        {
            yield break;
        }

        var schemas = candidateSchemas.ToArray();
        Array.Sort(schemas, StringComparer.Ordinal);

        var schemaFits = new SchemaFit[schemas.Length];
        for (var i = 0; i < schemaFits.Length; i++)
        {
            schemaFits[i] = new SchemaFit();
        }

        foreach (var fieldResolution in fieldResolutions)
        {
            for (var i = 0; i < schemas.Length; i++)
            {
                var schemaName = schemas[i];
                var fit = schemaFits[i];

                if (fieldResolution.ContainsSchema(schemaName))
                {
                    fit.Resolvable++;

                    if (fieldResolution.HasRequirements(schemaName))
                    {
                        fit.WithRequirements++;
                    }
                }
                else
                {
                    foreach (var spilloverSchema in fieldResolution.Schemas)
                    {
                        if (!spilloverSchema.Equals(schemaName, StringComparison.Ordinal))
                        {
                            fit.SpilloverSchemas.Add(spilloverSchema);
                        }
                    }
                }
            }
        }

        var rankedSchemas = new List<(string SchemaName, double Cost)>(schemas.Length);
        var totalFields = fieldResolutions.Count;

        for (var i = 0; i < schemas.Length; i++)
        {
            rankedSchemas.Add((schemas[i], schemaFits[i].ComputeCost(totalFields)));
        }

        rankedSchemas.Sort(
            static (left, right) =>
            {
                var costComparison = left.Cost.CompareTo(right.Cost);
                return costComparison != 0
                    ? costComparison
                    : string.CompareOrdinal(left.SchemaName, right.SchemaName);
            });

        foreach (var rankedSchema in rankedSchemas)
        {
            yield return rankedSchema;
        }

        static void CollectCandidateSchemas(
            FusionSchemaDefinition compositeSchema,
            ITypeDefinition type,
            IReadOnlyList<ISelectionNode> selections,
            HashSet<string> candidateSchemas,
            HashSet<string>? opaqueSchemas)
        {
            if (type is not FusionComplexTypeDefinition complexType)
            {
                return;
            }

            foreach (var selection in selections)
            {
                switch (selection)
                {
                    case FieldNode fieldNode:
                        if (fieldNode.Name.Value == IntrospectionFieldNames.TypeName)
                        {
                            // __typename is resolvable on any schema, so it normally does not
                            // constrain schema choice. The exception is an @interfaceObject-opaque
                            // position: the stand-in cannot provide an authoritative concrete
                            // __typename, so identity recovery requires a concrete-aware source
                            // (one where the interface is not a stand-in), reached through its
                            // covering interface lookup.
                            if (complexType is FusionInterfaceTypeDefinition interfaceType
                                && interfaceType.Sources.Any(t => t.IsInterfaceObject))
                            {
                                foreach (var source in interfaceType.Sources)
                                {
                                    if (!source.IsInterfaceObject)
                                    {
                                        candidateSchemas.Add(source.SchemaName);
                                    }
                                }
                            }

                            continue;
                        }

                        var field = complexType.Fields.GetField(fieldNode.Name.Value, allowInaccessibleFields: true);

                        if (field is { Name: "node", Type: IInterfaceTypeDefinition { Name: "Node" } })
                        {
                            continue;
                        }

                        if (!compositeSchema.TryGetFieldResolution(complexType, field.Name, out var fieldResolution))
                        {
                            continue;
                        }

                        foreach (var schemaName in fieldResolution.CandidateSchemas)
                        {
                            if (opaqueSchemas?.Contains(schemaName) != true)
                            {
                                candidateSchemas.Add(schemaName);
                            }
                        }

                        break;

                    case InlineFragmentNode inlineFragmentNode:
                        var typeCondition = type;

                        if (inlineFragmentNode.TypeCondition is not null)
                        {
                            typeCondition = compositeSchema.Types.GetType(
                                inlineFragmentNode.TypeCondition.Name.Value,
                                allowInaccessibleFields: true);
                        }

                        // Narrowing an @interfaceObject-opaque interface to a concrete possible type
                        // observes identity: the stand-in cannot authoritatively tell whether a
                        // value is that concrete type, so a concrete-aware source (one where the
                        // interface is not a stand-in) must recover it through its covering
                        // interface lookup. Mirrors the interface-level __typename handling above so
                        // a fragment that selects only __typename still yields a candidate schema.
                        var fragmentOpaqueSchemas = opaqueSchemas;

                        if (complexType is FusionInterfaceTypeDefinition fragmentParentInterface
                            && typeCondition is FusionObjectTypeDefinition fragmentObjectType
                            && fragmentParentInterface.Sources.Any(t => t.IsInterfaceObject))
                        {
                            foreach (var source in fragmentParentInterface.Sources)
                            {
                                if (!source.IsInterfaceObject)
                                {
                                    candidateSchemas.Add(source.SchemaName);
                                }
                                else if (!fragmentObjectType.Sources.TryGetMember(source.SchemaName, out _))
                                {
                                    // A stand-in schema cannot evaluate the type condition, so the
                                    // fields below it do not make the stand-in a candidate.
                                    if (ReferenceEquals(fragmentOpaqueSchemas, opaqueSchemas))
                                    {
                                        fragmentOpaqueSchemas = opaqueSchemas is null ? [] : [.. opaqueSchemas];
                                    }

                                    fragmentOpaqueSchemas!.Add(source.SchemaName);
                                }
                            }
                        }

                        CollectCandidateSchemas(
                            compositeSchema,
                            typeCondition,
                            inlineFragmentNode.SelectionSet.Selections,
                            candidateSchemas,
                            fragmentOpaqueSchemas);
                        break;
                }
            }
        }

        static void CollectFieldResolutions(
            FusionSchemaDefinition compositeSchema,
            ITypeDefinition type,
            IReadOnlyList<ISelectionNode> selections,
            List<FieldResolutionInfo> fieldResolutions)
        {
            if (type is not FusionComplexTypeDefinition complexType)
            {
                return;
            }

            foreach (var selection in selections)
            {
                switch (selection)
                {
                    case FieldNode fieldNode:
                        if (fieldNode.Name.Value == IntrospectionFieldNames.TypeName)
                        {
                            continue;
                        }

                        var field = complexType.Fields.GetField(fieldNode.Name.Value, allowInaccessibleFields: true);

                        if (field is { Name: "node", Type: IInterfaceTypeDefinition { Name: "Node" } })
                        {
                            continue;
                        }

                        if (!compositeSchema.TryGetFieldResolution(complexType, field.Name, out var fieldResolution))
                        {
                            continue;
                        }

                        fieldResolutions.Add(fieldResolution);

                        if (fieldNode.SelectionSet is not null)
                        {
                            CollectFieldResolutions(
                                compositeSchema,
                                field.Type.AsTypeDefinition(),
                                fieldNode.SelectionSet.Selections,
                                fieldResolutions);
                        }

                        break;

                    case InlineFragmentNode inlineFragmentNode:
                        var typeCondition = type;

                        if (inlineFragmentNode.TypeCondition is not null)
                        {
                            typeCondition = compositeSchema.Types.GetType(
                                inlineFragmentNode.TypeCondition.Name.Value,
                                allowInaccessibleFields: true);
                        }

                        CollectFieldResolutions(
                            compositeSchema,
                            typeCondition,
                            inlineFragmentNode.SelectionSet.Selections,
                            fieldResolutions);
                        break;
                }
            }
        }
    }

    private sealed class SchemaFit
    {
        public int Resolvable { get; set; }

        public int WithRequirements { get; set; }

        public HashSet<string> SpilloverSchemas { get; } = [with(StringComparer.Ordinal)];

        public double ComputeCost(int totalFields)
        {
            if (totalFields == 0)
            {
                return 0.0;
            }

            var coverageRatio = (double)Resolvable / totalFields;
            var baseCost = (1.0 - coverageRatio) * (1.0 - coverageRatio) * 20.0;
            var spilloverPenalty = SpilloverSchemas.Count * 5.0;
            var requirementPenalty = WithRequirements * 2.0;

            return baseCost + spilloverPenalty + requirementPenalty;
        }
    }
}
