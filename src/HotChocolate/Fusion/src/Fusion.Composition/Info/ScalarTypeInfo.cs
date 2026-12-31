using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record ScalarTypeInfo(IScalarTypeDefinition Scalar, MutableSchemaDefinition Schema);
