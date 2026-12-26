using System.Text.Json.Serialization;

namespace Mocha.Transport.Kafka;

[JsonSerializable(typeof(string[]))]
internal sealed partial class KafkaJsonContext : JsonSerializerContext;
