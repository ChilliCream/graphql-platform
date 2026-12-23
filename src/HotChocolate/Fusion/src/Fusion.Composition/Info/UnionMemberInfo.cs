using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record UnionMemberInfo(
    MutableObjectTypeDefinition MemberType,
    MutableUnionTypeDefinition UnionType,
    MutableSchemaDefinition Schema);
