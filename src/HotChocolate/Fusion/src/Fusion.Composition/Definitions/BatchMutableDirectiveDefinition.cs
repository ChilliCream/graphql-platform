using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@batch</c> directive marks a field of a connector schema as resolving several keys in one
/// request.
/// </summary>
internal sealed class BatchMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public BatchMutableDirectiveDefinition(MutableScalarTypeDefinition intType)
        : base(WellKnownDirectiveNames.Batch)
    {
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.MaxSize, intType));

        Locations = DirectiveLocation.FieldDefinition;
    }
}
