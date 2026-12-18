using System.Collections.Immutable;
using HotChocolate.Features;
using HotChocolate.Fusion.Types.Collections;
using HotChocolate.Fusion.Types.Metadata;

namespace HotChocolate.Fusion.Types.Completion;

internal readonly ref struct CompositeObjectTypeCompletionContext(
    FusionDirectiveCollection directives,
    FusionInterfaceTypeDefinitionCollection interfaces,
    SourceObjectTypeCollection sources,
    ImmutableArray<Lookup> possibleLookups,
    IFeatureCollection features)
{
    public FusionDirectiveCollection Directives { get; } = directives;

    public FusionInterfaceTypeDefinitionCollection Interfaces { get; } = interfaces;

    public SourceObjectTypeCollection Sources { get; } = sources;

    public ImmutableArray<Lookup> PossibleLookups { get; } = possibleLookups;

    public IFeatureCollection Features { get; } = features;
}
