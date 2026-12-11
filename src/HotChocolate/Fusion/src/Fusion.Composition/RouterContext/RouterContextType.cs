using System.Collections.Immutable;

namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// An input object type of the router context.
/// </summary>
/// <param name="Name">The name of the type.</param>
/// <param name="Fields">The fields of the type from all owners.</param>
internal sealed record RouterContextType(string Name, ImmutableArray<RouterContextField> Fields);
