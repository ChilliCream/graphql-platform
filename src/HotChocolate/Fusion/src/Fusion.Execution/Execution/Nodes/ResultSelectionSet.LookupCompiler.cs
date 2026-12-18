using HotChocolate.Fusion.Types;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Nodes;

internal sealed partial class ResultSelectionSet
{
    /// <summary>
    /// Compiles a lookup for each distinct combination of matching fragments.
    /// The original selections and fragments remain available for plan serialization.
    /// </summary>
    private sealed class LookupCompiler(ISchemaDefinition? schema)
    {
        public ISchemaDefinition? Schema { get; } = schema;

        public (ResultSelectionLookup Default, TypeLookups? ByType) CompileFragments(
            ResultSelectionSet set)
        {
            var fusion = Schema as FusionSchemaDefinition;
            Dictionary<IComplexTypeDefinition, List<Contribution>>? matches = null;
            List<Contribution>? unconditional = null;
            var hasAbstractConditions = false;

            for (var i = 0; i < set._fragments.Length; i++)
            {
                var fragment = set._fragments[i];
                var body = fragment.Body;
                if (body._lookup == ResultSelectionLookup.Empty
                    && body._typeLookups is null)
                {
                    continue;
                }

                if (fragment.TypeCondition is IObjectTypeDefinition concrete)
                {
                    Register(concrete);
                    continue;
                }

                if (body._typeLookups is { } nested)
                {
                    foreach (var type in nested.ConcreteTypes)
                    {
                        if (Matches(fragment.TypeCondition, type))
                        {
                            Register(type);
                        }
                    }
                }

                if (body._lookup == ResultSelectionLookup.Empty && body._typeLookups?.Abstract is null)
                {
                    continue;
                }

                if (fragment.TypeCondition is null)
                {
                    if (body._lookup != ResultSelectionLookup.Empty)
                    {
                        unconditional ??= [];
                        unconditional.Add(new Contribution(i, body._lookup));
                    }
                }
                else if (fusion is not null)
                {
                    hasAbstractConditions |= GetIndex(fragment.TypeCondition) >= 0;
                }
                else
                {
                    foreach (var type in GetPossibleTypes(fragment.TypeCondition))
                    {
                        Register(type);
                    }
                }

                hasAbstractConditions |= body._typeLookups?.Abstract is not null;
            }

            var fallback = unconditional is null ? set._lookup : Combine(set, unconditional);
            var abstractLookups = hasAbstractConditions && fusion is not null
                ? CompileAbstract(set, fusion.AbstractTypeMemberships, fallback)
                : null;

            if (matches is null && abstractLookups is null)
            {
                return (fallback, null);
            }

            var lookups = new TypeLookups(matches?.Count ?? 0, abstractLookups);
            if (matches is not null)
            {
                CompileConcrete(set, matches, fallback, lookups);
            }

            return (fallback, lookups);

            void Register(IComplexTypeDefinition type)
            {
                matches ??= [with(ReferenceEqualityComparer.Instance)];
                if (!matches.ContainsKey(type))
                {
                    matches.Add(type, []);
                }
            }
        }

        private void CompileConcrete(
            ResultSelectionSet set,
            Dictionary<IComplexTypeDefinition, List<Contribution>> matches,
            ResultSelectionLookup fallback,
            TypeLookups lookups)
        {
            for (var i = 0; i < set._fragments.Length; i++)
            {
                var fragment = set._fragments[i];
                var body = fragment.Body;
                if (fragment.TypeCondition is IObjectTypeDefinition concrete)
                {
                    if (matches.TryGetValue(concrete, out var contributions))
                    {
                        Add(contributions, i, body.GetLookup(concrete));
                    }

                    continue;
                }

                foreach (var (type, contributions) in matches)
                {
                    if (Matches(fragment.TypeCondition, type))
                    {
                        Add(contributions, i, body.GetLookup(type));
                    }
                }
            }

            var index = 0;
            foreach (var (type, contributions) in matches)
            {
                var lookup = contributions.Count == 0 ? fallback : Combine(set, contributions);
                lookups.Add(index++, type, lookup);
            }
        }

        private AbstractLookups CompileAbstract(
            ResultSelectionSet set,
            ulong[][] memberships,
            ResultSelectionLookup fallback)
        {
            var contributions = new List<Contribution>();
            return new AbstractLookups(set, memberships, Compile);

            ResultSelectionLookup Compile(int id)
            {
                contributions.Clear();
                for (var index = 0; index < set._fragments.Length; index++)
                {
                    var fragment = set._fragments[index];
                    if (fragment.TypeCondition is null
                        || Matches(fragment.TypeCondition, memberships[id]))
                    {
                        var body = fragment.Body;
                        Add(contributions, index, body._typeLookups?.Abstract?.GetLookup(id) ?? body._lookup);
                    }
                }

                return contributions.Count == 0 ? fallback : Combine(set, contributions);
            }
        }

        private static void Add(List<Contribution> contributions, int index, ResultSelectionLookup lookup)
        {
            if (lookup != ResultSelectionLookup.Empty)
            {
                contributions.Add(new Contribution(index, lookup));
            }
        }

        private bool Matches(ITypeDefinition? condition, IComplexTypeDefinition type)
        {
            if (condition is null)
            {
                return true;
            }

            return Schema is FusionSchemaDefinition fusion && type is FusionComplexTypeDefinition complex
                ? Matches(condition, fusion.AbstractTypeMemberships[complex.AbstractTypeMembershipId])
                : condition.IsAssignableFrom(type);
        }

        private static bool Matches(ITypeDefinition condition, ulong[] bits)
        {
            var index = GetIndex(condition);
            return index >= 0 && (bits[index >> 6] & (1UL << index)) != 0;
        }

        private IEnumerable<IComplexTypeDefinition> GetPossibleTypes(ITypeDefinition condition)
        {
            foreach (var type in Schema!.GetPossibleTypes(condition))
            {
                yield return type;
            }

            foreach (var type in Schema.Types)
            {
                if (type is IInterfaceTypeDefinition contract && condition.IsAssignableFrom(contract))
                {
                    yield return contract;
                }
            }
        }

        private ResultSelectionLookup Combine(
            ResultSelectionSet set,
            List<Contribution> contributions)
        {
            if (set._lookup == ResultSelectionLookup.Empty && contributions.Count == 1)
            {
                return contributions[0].Lookup;
            }

            var fields = new List<ResultSelection>();
            List<SourceResponseNameMapping>? mappings = set._sourceResponseNameMappings is { } direct
                ? [.. direct]
                : null;
            var fieldIndex = 0;

            foreach (var contribution in contributions)
            {
                var index = set._fragments[contribution.Index].FieldIndex;
                fields.AddRange(set._selections.AsSpan(fieldIndex, index - fieldIndex));
                fieldIndex = index;
                fields.AddRange(contribution.Lookup.Fields);
                if (contribution.Lookup.HasSourceResponseNameMappings)
                {
                    mappings ??= [];
                    mappings.AddRange(contribution.Lookup.Mappings);
                }
            }

            fields.AddRange(set._selections.AsSpan(fieldIndex));
            return CreateLookup(fields.ToArray(), hasRepeatedFields: true, mappings?.ToArray());
        }

        public ResultSelectionLookup CreateLookup(
            ResultSelection[] fields,
            bool hasRepeatedFields,
            SourceResponseNameMapping[]? mappings)
        {
            if (mappings is null && !Array.Exists(fields, static field => field.Child is not null))
            {
                return ResultSelectionLookup.Empty;
            }

            if (!hasRepeatedFields)
            {
                return new ResultSelectionLookup(
                    Array.FindAll(fields, static field => field.Child is not null),
                    mappings);
            }

            var children = new Dictionary<string, List<ResultSelectionSet>>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                if (field.Child is not { } child)
                {
                    continue;
                }

                if (!children.TryGetValue(field.ResponseName, out var sets))
                {
                    sets = [];
                    children.Add(field.ResponseName, sets);
                }

                sets.Add(child);
            }

            var merged = new ResultSelection[children.Count];
            var index = 0;
            foreach (var (name, sets) in children)
            {
                merged[index++] = new ResultSelection(name, sets.Count == 1 ? sets[0] : Merge(sets));
            }

            return new ResultSelectionLookup(merged, mappings);
        }

        private ResultSelectionSet Merge(List<ResultSelectionSet> sets)
        {
            var fields = new List<ResultSelection>();
            var fragments = new List<ResultFragment>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            List<SourceResponseNameMapping>? mappings = null;
            var opaque = false;

            foreach (var set in sets)
            {
                foreach (var fragment in set._fragments)
                {
                    fragments.Add(new ResultFragment(
                        fragment.TypeCondition,
                        fragment.Body,
                        fields.Count + fragment.FieldIndex));
                }

                fields.AddRange(set._selections);
                names.UnionWith(set._allResponseNames);
                opaque |= set.ProducesOpaqueElements;
                if (set._sourceResponseNameMappings is { } aliases)
                {
                    mappings ??= [];
                    mappings.AddRange(aliases);
                }
            }

            return new ResultSelectionSet(
                this,
                fields.ToArray(),
                hasRepeatedFields: true,
                fragments.ToArray(),
                [.. names],
                mappings?.ToArray())
            {
                ProducesOpaqueElements = opaque
            };
        }

        private readonly record struct Contribution(int Index, ResultSelectionLookup Lookup);
    }
}
