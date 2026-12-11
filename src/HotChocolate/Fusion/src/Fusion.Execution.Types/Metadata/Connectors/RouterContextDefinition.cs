using System.Collections.Immutable;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// The inaccessible input object graph rooted at <c>RouterContext</c>. Field directives
/// on the input syntax nodes retain the router context bindings and their arguments.
/// </summary>
public sealed record RouterContextDefinition(
    InputObjectTypeDefinitionNode RootType,
    ImmutableDictionary<string, InputObjectTypeDefinitionNode> InputTypes);
