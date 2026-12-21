using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The Apollo <c>ConnectBatch</c> input limits how many entities a batch connector sends in one
/// request.
/// </summary>
internal sealed class ApolloConnectBatchMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public ApolloConnectBatchMutableInputObjectTypeDefinition(string name, IInputType intType)
        : base(name)
    {
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.MaxSize, intType));
    }
}
