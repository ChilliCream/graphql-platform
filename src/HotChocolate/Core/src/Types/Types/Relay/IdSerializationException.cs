#nullable disable

using System.Buffers;
using HotChocolate.Execution.Relay;

namespace HotChocolate.Types.Relay;

public class IdSerializationException
    : GraphQLException
{
    public IdSerializationException(
        string message,
        OperationStatus operationStatus,
        string originalValue)
        : base(ErrorBuilder.New()
            .SetMessage(message)
            .SetExtension(nameof(operationStatus), operationStatus)
            .SetExtension(
                nameof(originalValue),
                NodeIdErrorHelper.ShortenReportedValue(originalValue))
            .Build())
    {
    }
}
