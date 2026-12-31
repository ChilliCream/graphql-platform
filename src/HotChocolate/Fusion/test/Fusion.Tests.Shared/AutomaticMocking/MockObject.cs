using HotChocolate.Types;

namespace HotChocolate.Fusion;

internal sealed record MockObject(
    object? Id,
    ObjectType Type,
    int? Index = null);
