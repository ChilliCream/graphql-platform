using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The Apollo <c>ConnectorErrors</c> input maps an error response of a connector or a source to
/// the message and extensions of a GraphQL error.
/// </summary>
internal sealed class ApolloConnectorErrorsMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public ApolloConnectorErrorsMutableInputObjectTypeDefinition(
        string name,
        IInputType selectionType)
        : base(name)
    {
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Message, selectionType));
        Fields.Add(
            new MutableInputFieldDefinition(WellKnownArgumentNames.Extensions, selectionType));
    }
}
