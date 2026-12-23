using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>ConnectorErrorsInput</c> input describes how a connector maps an error response to a
/// GraphQL error.
/// </summary>
internal sealed class ConnectorErrorsInputMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public ConnectorErrorsInputMutableInputObjectTypeDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownTypeNames.ConnectorErrorsInput)
    {
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Message, stringType));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Extensions, stringType));
    }
}
