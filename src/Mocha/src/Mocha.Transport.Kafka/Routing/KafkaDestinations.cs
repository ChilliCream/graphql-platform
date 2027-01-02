using System.Diagnostics.CodeAnalysis;

namespace Mocha.Transport.Kafka;

internal static class KafkaDestinations
{
    /// <summary>
    /// Reads the topic of an address in one of the forms <c>kafka:t/name</c>, <c>topic:name</c> and
    /// <c>kafka://host:port/t/name</c>. The name is returned as written, so Kafka may not allow it.
    /// </summary>
    public static bool TryGetTopicName(
        string schema,
        Uri topologyAddress,
        Uri address,
        [NotNullWhen(true)] out string? topicName)
    {
        topicName = null;

        // The parsed parts of a URI drop or rewrite characters, which would name another topic.
        var rest = address.OriginalString.AsSpan();
        rest = rest[(rest.IndexOf(':') + 1)..];

        if (address.Scheme == schema)
        {
            if (rest.StartsWith("//"))
            {
                if (address.Host.Length > 0
                    && (!address.Host.EqualsOrdinalIgnoreCase(topologyAddress.Host)
                        || address.Port != topologyAddress.Port))
                {
                    return false;
                }

                rest = rest[2..];
                rest = rest[(rest.IndexOf('/') + 1)..];
            }

            rest = rest.TrimStart('/');

            if (!rest.StartsWith("t/"))
            {
                return false;
            }

            rest = rest[2..];
        }
        else if (address.Scheme != "topic")
        {
            return false;
        }

        topicName = rest.ToString();
        return true;
    }
}
