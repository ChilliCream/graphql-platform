using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>HttpHeaderInput</c> input describes a header that a connector sends with a request.
/// </summary>
internal sealed class HttpHeaderInputMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public HttpHeaderInputMutableInputObjectTypeDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownTypeNames.HttpHeaderInput)
    {
        Fields.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Name,
                new NonNullType(stringType)));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Value, stringType));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.From, stringType));
    }
}
