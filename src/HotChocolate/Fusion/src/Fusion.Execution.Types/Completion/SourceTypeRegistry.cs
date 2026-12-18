using System.Collections.Immutable;
using HotChocolate.Fusion.Types.Collections;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Types.Completion;

/// <summary>
/// Provides source types and their lookups independently of type completion order.
/// </summary>
internal sealed class SourceTypeRegistry
{
    private readonly Dictionary<string, SourceObjectTypeCollection> _objects
        = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, SourceInterfaceTypeCollection> _interfaces
        = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, SourceUnionTypeCollection> _unions
        = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, List<SourceUnionTypeCollection>> _unionsByMember
        = [with(StringComparer.Ordinal)];

    public SourceTypeRegistry(CompositeSchemaBuilderContext context)
    {
        foreach (var type in context.TypeDefinitions)
        {
            switch (type)
            {
                case FusionObjectTypeDefinition:
                    var objectType = context.GetTypeDefinition<ObjectTypeDefinitionNode>(type.Name);
                    _objects.Add(
                        type.Name,
                        CompletionTools.CreateSourceObjectTypeCollection(objectType, context));
                    break;

                case FusionInterfaceTypeDefinition:
                    var interfaceType =
                        context.GetTypeDefinition<InterfaceTypeDefinitionNode>(type.Name);
                    _interfaces.Add(
                        type.Name,
                        CompletionTools.CreateSourceInterfaceTypeCollection(
                            interfaceType,
                            context));
                    break;

                case FusionUnionTypeDefinition unionType:
                    AddUnion(unionType, context);
                    break;
            }
        }
    }

    private void AddUnion(FusionUnionTypeDefinition type, CompositeSchemaBuilderContext context)
    {
        var definition = context.GetTypeDefinition<UnionTypeDefinitionNode>(type.Name);
        var sources = CompletionTools.CreateSourceUnionTypeCollection(definition, context);
        _unions.Add(type.Name, sources);

        if (type.IsInaccessible)
        {
            return;
        }

        foreach (var member in definition.Types)
        {
            if (!_unionsByMember.TryGetValue(member.Name.Value, out var unions))
            {
                unions = [];
                _unionsByMember.Add(member.Name.Value, unions);
            }

            unions.Add(sources);
        }
    }

    public SourceObjectTypeCollection GetSources(FusionObjectTypeDefinition type)
        => _objects[type.Name];

    public SourceInterfaceTypeCollection GetSources(FusionInterfaceTypeDefinition type)
        => _interfaces[type.Name];

    public SourceUnionTypeCollection GetSources(FusionUnionTypeDefinition type)
        => _unions[type.Name];

    public ImmutableArray<Lookup> GetPossibleLookups(
        FusionComplexTypeDefinition type,
        FusionInterfaceTypeDefinitionCollection interfaces,
        ISourceComplexTypeCollection<ISourceComplexType> sources)
    {
        var unions = type.IsInaccessible ? null : _unionsByMember.GetValueOrDefault(type.Name);
        ImmutableArray<Lookup> first = [];
        ImmutableArray<Lookup>.Builder? lookups = null;

        foreach (var source in sources)
        {
            AddLookups(source.Lookups);

            for (var i = 0; i < interfaces.Count; i++)
            {
                var interfaceType = interfaces[i];
                if (source.Implements.Contains(interfaceType.Name)
                    && GetSources(interfaceType).TryGetMember(source.SchemaName, out var member))
                {
                    AddLookups(member.Lookups);
                }
            }

            if (unions is not null && source is SourceObjectType objectSource)
            {
                foreach (var union in unions)
                {
                    if (union.TryGetMember(source.SchemaName, out var unionSource)
                        && objectSource.MemberOf.Contains(unionSource.Name))
                    {
                        AddLookups(unionSource.Lookups);
                    }
                }
            }
        }

        // An @interfaceObject lookup covers concrete types absent from the stand-in schema.
        if (type is FusionObjectTypeDefinition)
        {
            for (var i = 0; i < interfaces.Count; i++)
            {
                var interfaceType = interfaces[i];
                foreach (var source in GetSources(interfaceType).Members)
                {
                    if (source.IsInterfaceObject && !sources.ContainsSchema(source.SchemaName))
                    {
                        AddLookups(source.Lookups);
                    }
                }
            }
        }

        return lookups?.ToImmutable() ?? first;

        void AddLookups(ImmutableArray<Lookup> items)
        {
            if (items.IsEmpty)
            {
                return;
            }

            if (first.IsEmpty)
            {
                first = items;
                return;
            }

            lookups ??= first.ToBuilder();
            lookups.AddRange(items);
        }
    }
}
