using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>fusion__HttpHeader</c> input describes a header that a connector sends with a request.
/// </summary>
internal sealed class FusionHttpHeaderMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public FusionHttpHeaderMutableInputObjectTypeDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownTypeNames.FusionHttpHeader)
    {
        Fields.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Name,
                new NonNullType(stringType)));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Value, stringType));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.From, stringType));
    }
}
