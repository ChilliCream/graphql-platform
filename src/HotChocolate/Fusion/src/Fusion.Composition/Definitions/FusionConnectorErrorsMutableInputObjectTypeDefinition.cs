using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>fusion__ConnectorErrors</c> input describes how a connector maps an error response to a
/// GraphQL error.
/// </summary>
internal sealed class FusionConnectorErrorsMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public FusionConnectorErrorsMutableInputObjectTypeDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownTypeNames.FusionConnectorErrors)
    {
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Message, stringType));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Extensions, stringType));
    }
}
