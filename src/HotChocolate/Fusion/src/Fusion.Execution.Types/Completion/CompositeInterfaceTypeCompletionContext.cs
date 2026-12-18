using System.Collections.Immutable;
using HotChocolate.Features;
using HotChocolate.Fusion.Types.Collections;
using HotChocolate.Fusion.Types.Metadata;

namespace HotChocolate.Fusion.Types.Completion;

internal readonly ref struct CompositeInterfaceTypeCompletionContext(
    FusionDirectiveCollection directives,
    FusionInterfaceTypeDefinitionCollection interfaces,
    SourceInterfaceTypeCollection sources,
    ImmutableArray<Lookup> possibleLookups,
    IFeatureCollection features)
{
    public FusionDirectiveCollection Directives { get; } = directives;

    public FusionInterfaceTypeDefinitionCollection Interfaces { get; } = interfaces;

    public SourceInterfaceTypeCollection Sources { get; } = sources;

    public ImmutableArray<Lookup> PossibleLookups { get; } = possibleLookups;

    public IFeatureCollection Features { get; } = features;
}
