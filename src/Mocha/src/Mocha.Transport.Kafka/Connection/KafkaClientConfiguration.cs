using System.Collections.Frozen;
using Confluent.Kafka;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Creates the client configurations of the transport. The transport owns the settings that its
/// guarantees depend on, and a delegate that changes one of them fails.
/// </summary>
internal static class KafkaClientConfiguration
{
    private static readonly FrozenDictionary<string, string?> s_producerSettings =
        new Dictionary<string, string?>
        {
            ["enable.idempotence"] = "true",
            ["acks"] = "all",
            ["partitioner"] = "murmur2_random",
            // A transactional producer rejects every record outside a transaction.
            ["transactional.id"] = null,
            // Without these the client does not complete a produce with the answer of the broker.
            ["dotnet.producer.enable.background.poll"] = "true",
            ["dotnet.producer.enable.delivery.reports"] = "true"
        }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, string?> s_consumerSettings =
        new Dictionary<string, string?>
        {
            ["enable.auto.commit"] = "false",
            ["enable.auto.offset.store"] = "false",
            ["auto.offset.reset"] = "error",
            // Tells the transport that a partition is read, also when it has no records.
            ["enable.partition.eof"] = "true",
            ["partition.assignment.strategy"] = "cooperative-sticky",
            ["group.protocol"] = "classic",
            // Each stream endpoint has its own group, so no delegate can set one.
            ["group.id"] = null
        }.ToFrozenDictionary();

    public static ProducerConfig CreateProducer(KafkaTransportConfiguration configuration)
    {
        var config = new ProducerConfig { BootstrapServers = configuration.BootstrapServers };
        config.Apply(s_producerSettings);

        foreach (var configure in configuration.ProducerConfigurations)
        {
            configure(config);
        }

        config.EnsureUnchanged(s_producerSettings, "ConfigureProducer");

        return config;
    }

    public static ConsumerConfig CreateConsumer(KafkaTransportConfiguration configuration)
    {
        // Without the check the client delivers a damaged record, or stops at it without an error.
        var config = new ConsumerConfig { BootstrapServers = configuration.BootstrapServers, CheckCrcs = true };
        config.Apply(s_consumerSettings);

        foreach (var configure in configuration.ConsumerConfigurations)
        {
            configure(config);
        }

        config.EnsureUnchanged(s_consumerSettings, "ConfigureConsumer");

        return config;
    }

    private static void Apply(this Config config, FrozenDictionary<string, string?> settings)
    {
        foreach (var (name, value) in settings)
        {
            if (value is not null)
            {
                config.Set(name, value);
            }
        }
    }

    private static void EnsureUnchanged(
        this Config config,
        FrozenDictionary<string, string?> settings,
        string configureMethod)
    {
        foreach (var (key, value) in config)
        {
            if (settings.TryGetValue(GetCanonicalName(key), out var owned) && !IsSameValue(owned, value))
            {
                throw ThrowHelper.OwnedSettingChanged(configureMethod, key);
            }
        }

        foreach (var (name, value) in settings)
        {
            // A removed setting would fall back to the default of the client.
            if (value is not null && config.Get(name) is null)
            {
                throw ThrowHelper.OwnedSettingChanged(configureMethod, name);
            }
        }
    }

    /// <summary>
    /// Returns the name under which a setting is owned. The client also accepts topic settings with a
    /// <c>topic.</c> prefix, and <c>request.required.acks</c> for <c>acks</c>.
    /// </summary>
    private static string GetCanonicalName(string name)
    {
        if (name.StartsWith("topic.", StringComparison.Ordinal))
        {
            name = name["topic.".Length..];
        }

        return name == "request.required.acks" ? "acks" : name;
    }

    private static bool IsSameValue(string? owned, string? value)
        => owned is null || value is null ? owned == value : Normalize(owned) == Normalize(value);

    private static string Normalize(string value)
        => value.ToLowerInvariant() switch
        {
            // "-1" is how the client writes "all" acknowledgements.
            "-1" => "all",
            "t" or "1" => "true",
            "f" or "0" => "false",
            var other => other
        };
}
