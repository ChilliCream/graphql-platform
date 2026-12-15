using HotChocolate.Features;

namespace HotChocolate.Types.Mutable;

public static class TypeExtensions
{
    public static bool IsTypeExtension(this IType type)
        => type is IFeatureProvider featureProvider
            && featureProvider.Features.Get<TypeExtensionMarker>() is not null;
}
