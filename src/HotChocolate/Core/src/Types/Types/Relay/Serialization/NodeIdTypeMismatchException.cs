using HotChocolate.Execution.Relay;

namespace HotChocolate.Types.Relay;

public sealed class NodeIdTypeMismatchException(string typeName, string expectedTypeName)
    : GraphQLException(CreateError(NodeIdErrorHelper.ShortenReportedValue(typeName), expectedTypeName))
{
    private static IError CreateError(string typeName, string expectedTypeName)
        => ErrorBuilder.New()
            .SetMessage(
                "The node id type name `{0}` does not match the expected type name `{1}`.",
                typeName,
                expectedTypeName)
            .SetExtension(nameof(typeName), typeName)
            .SetExtension(nameof(expectedTypeName), expectedTypeName)
            .Build();
}
