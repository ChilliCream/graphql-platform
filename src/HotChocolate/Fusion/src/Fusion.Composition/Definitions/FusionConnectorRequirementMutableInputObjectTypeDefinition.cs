using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>fusion__ConnectorRequirement</c> input describes an argument of a connected field that
/// the key of its generated lookup supplies.
/// </summary>
internal sealed class FusionConnectorRequirementMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public FusionConnectorRequirementMutableInputObjectTypeDefinition(
        MutableScalarTypeDefinition stringType)
        : base(WellKnownTypeNames.FusionConnectorRequirement)
    {
        Fields.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Argument,
                new NonNullType(stringType)));
        Fields.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Map,
                new NonNullType(stringType)));
    }
}
