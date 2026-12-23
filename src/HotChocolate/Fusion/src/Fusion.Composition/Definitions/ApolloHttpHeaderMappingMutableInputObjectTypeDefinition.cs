using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The Apollo <c>HTTPHeaderMapping</c> input describes a header that a connector or a source
/// sends, either propagated from the incoming request or set to a value.
/// </summary>
internal sealed class ApolloHttpHeaderMappingMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public ApolloHttpHeaderMappingMutableInputObjectTypeDefinition(
        string name,
        IInputType stringType)
        : base(name)
    {
        Fields.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Name,
                new NonNullType(stringType)));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.From, stringType));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Value, stringType));
    }
}
