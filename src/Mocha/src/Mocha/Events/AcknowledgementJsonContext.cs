using System.Text.Json.Serialization;

namespace Mocha.Events;

[JsonSerializable(typeof(AcknowledgedEvent))]
[JsonSerializable(typeof(NotAcknowledgedEvent))]
internal sealed partial class AcknowledgementJsonContext : JsonSerializerContext;
