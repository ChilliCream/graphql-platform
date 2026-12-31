#nullable enable

namespace HotChocolate.Types.Descriptors;

internal sealed record FieldRequirementFeature(string Requirements, Type? EntityType);
