using System.Collections;
using System.Collections.Immutable;
using System.Text;
using RabbitMQ.Client;

namespace Mocha.Transport.RabbitMQ;

/// <summary>
/// Tells which queues get a copy of a published message, by the bindings of a topology.
/// </summary>
internal static class RabbitMQDeliveryRouting
{
    /// <summary>
    /// Gets the names of the queues that get a copy, each once. An empty <paramref name="exchange"/> is the
    /// default exchange, which delivers to the queue named like the routing key, declared here or not.
    /// </summary>
    /// <param name="topology">The topology whose bindings are followed.</param>
    /// <param name="exchange">The exchange the message is published to.</param>
    /// <param name="routingKey">The routing key of the publish.</param>
    /// <param name="headers">The headers of the message as they are sent to the broker.</param>
    public static IReadOnlyList<string> GetQueues(
        RabbitMQMessagingTopology topology,
        string exchange,
        string routingKey,
        IDictionary<string, object?>? headers)
    {
        // The broker routes by these headers as it does by the routing key.
        var routingKeys = new List<string> { routingKey };
        AddSelectedKeys(routingKeys, headers, "CC");
        AddSelectedKeys(routingKeys, headers, "BCC");

        if (exchange.Length == 0)
        {
            return [.. routingKeys.Distinct()];
        }

        var queues = new List<string>();

        if (topology.FindExchange(exchange) is not { } first)
        {
            return queues;
        }

        var visited = new HashSet<RabbitMQExchange> { first };
        var pending = new Queue<RabbitMQExchange>();
        pending.Enqueue(first);

        while (pending.TryDequeue(out var current))
        {
            // The list also holds the bindings that end at the exchange.
            foreach (var binding in current.Bindings)
            {
                if (!ReferenceEquals(binding.Source, current)
                    || !Matches(current.Type, binding, routingKeys, headers))
                {
                    continue;
                }

                if (binding is RabbitMQQueueBinding { Destination.Name: var queue })
                {
                    if (!queues.Contains(queue))
                    {
                        queues.Add(queue);
                    }
                }
                else if (binding is RabbitMQExchangeBinding { Destination: var next } && visited.Add(next))
                {
                    pending.Enqueue(next);
                }
            }
        }

        return queues;
    }

    private static void AddSelectedKeys(
        List<string> routingKeys,
        IDictionary<string, object?>? headers,
        string name)
    {
        if (headers is null || !headers.TryGetValue(name, out var value) || value is not IList keys)
        {
            return;
        }

        foreach (var key in keys)
        {
            if (GetBytes(key) is { } bytes)
            {
                routingKeys.Add(Encoding.UTF8.GetString(bytes));
            }
        }
    }

    private static bool Matches(
        string exchangeType,
        RabbitMQBinding binding,
        List<string> routingKeys,
        IDictionary<string, object?>? headers)
        => exchangeType switch
        {
            RabbitMQExchangeType.Fanout => true,
            RabbitMQExchangeType.Direct => routingKeys.Contains(binding.RoutingKey),
            RabbitMQExchangeType.Topic => routingKeys.Exists(key => MatchesTopic(binding.RoutingKey, key)),
            RabbitMQExchangeType.Headers => MatchesHeaders(binding.Arguments, headers),
            _ => false
        };

    private static bool MatchesTopic(string pattern, string routingKey)
    {
        var words = SplitWords(routingKey);

        // reached[n] tells whether the part of the pattern read so far matches the first n words.
        var reached = new bool[words.Length + 1];
        reached[0] = true;

        foreach (var part in SplitWords(pattern))
        {
            if (part == "#")
            {
                for (var n = 1; n <= words.Length; n++)
                {
                    reached[n] |= reached[n - 1];
                }

                continue;
            }

            for (var n = words.Length; n > 0; n--)
            {
                reached[n] = reached[n - 1] && (part == "*" || part == words[n - 1]);
            }

            reached[0] = false;
        }

        return reached[words.Length];

        // The broker reads an empty key as no word, not as one empty word.
        static string[] SplitWords(string key) => key.Length == 0 ? [] : key.Split('.');
    }

    private static bool MatchesHeaders(
        ImmutableDictionary<string, object?> arguments,
        IDictionary<string, object?>? headers)
    {
        var mode = arguments.TryGetValue("x-match", out var value) && GetBytes(value) is { } bytes
            ? Encoding.UTF8.GetString(bytes)
            : "all";
        var any = mode.StartsWith("any", StringComparison.Ordinal);
        var withXHeaders = mode.EndsWith("-with-x", StringComparison.Ordinal);

        foreach (var (name, expected) in arguments)
        {
            if (name == "x-match" || (!withXHeaders && name.StartsWith("x-", StringComparison.Ordinal)))
            {
                continue;
            }

            var matches = headers is not null
                && headers.TryGetValue(name, out var actual)
                && (expected is null || AreEqual(expected, actual));

            if (matches == any)
            {
                return any;
            }
        }

        return !any;
    }

    // The broker compares numbers by their kind: whole numbers with a bound timestamp among them, floating
    // point numbers, and decimals with their scale. A timestamp that is sent equals no such value.
    private static bool AreEqual(object expected, object? actual)
    {
        if (GetBytes(expected) is { } bytes)
        {
            return GetBytes(actual) is { } actualBytes && bytes.AsSpan().SequenceEqual(actualBytes);
        }

        if (expected is AmqpTimestamp time)
        {
            expected = time.UnixTime;
        }

        if (IsWholeNumber(expected))
        {
            return IsWholeNumber(actual) && Convert.ToDecimal(expected) == Convert.ToDecimal(actual);
        }

        if (expected is float or double)
        {
            return actual is float or double && Convert.ToDouble(expected) == Convert.ToDouble(actual);
        }

        return AreSame(expected, actual);

        static bool IsWholeNumber(object? value)
            => value is sbyte or byte or short or ushort or int or uint or long or ulong;
    }

    // Inside a list or a table the broker also compares the type of a value.
    private static bool AreSame(object? expected, object? actual)
        => (expected, actual) switch
        {
            (null, null) => true,
            (string or byte[], string or byte[]) => GetBytes(expected).AsSpan().SequenceEqual(GetBytes(actual)),
            (BinaryTableValue x, BinaryTableValue y) => x.Bytes.AsSpan().SequenceEqual(y.Bytes),
            (decimal x, decimal y) => decimal.GetBits(x).AsSpan().SequenceEqual(decimal.GetBits(y)),
            (IDictionary x, IDictionary y) => x.Count == y.Count
                && x.Keys.Cast<object>().All(key => y.Contains(key) && AreSame(x[key], y[key])),
            (IList x, IList y) => x.Count == y.Count
                && Enumerable.Range(0, x.Count).All(i => AreSame(x[i], y[i])),
            // An empty table and an empty list are the same to the broker.
            (IDictionary { Count: 0 }, IList { Count: 0 }) => true,
            (IList { Count: 0 }, IDictionary { Count: 0 }) => true,
            _ => expected?.GetType() == actual?.GetType() && Equals(expected, actual)
        };

    private static byte[]? GetBytes(object? value)
        => value switch
        {
            string text => Encoding.UTF8.GetBytes(text),
            byte[] bytes => bytes,
            BinaryTableValue binary => binary.Bytes,
            _ => null
        };
}
