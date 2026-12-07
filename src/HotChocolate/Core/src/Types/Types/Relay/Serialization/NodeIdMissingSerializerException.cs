using HotChocolate.Execution.Relay;

namespace HotChocolate.Types.Relay;

public sealed class NodeIdMissingSerializerException(string typeName)
    : GraphQLException(CreateError(NodeIdErrorHelper.ShortenReportedValue(typeName)))
{
    private static IError CreateError(string typeName)
        => ErrorBuilder.New()
            .SetMessage("No serializer registered for type `{0}`.", typeName)
            .SetExtension(nameof(typeName), typeName)
            .Build();
}
