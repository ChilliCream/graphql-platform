namespace HotChocolate.Execution.Relay;

public sealed class NodeIdInvalidFormatException(object originalValue)
    : GraphQLException(ErrorBuilder.New()
        .SetMessage("The node ID string has an invalid format.")
        .SetExtension(
            nameof(originalValue),
            NodeIdErrorHelper.ShortenReportedValue(originalValue.ToString()))
        .Build());
