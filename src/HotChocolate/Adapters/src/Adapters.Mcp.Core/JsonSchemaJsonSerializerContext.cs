using System.Text.Json.Serialization;
using Json.Schema;

namespace HotChocolate.Adapters.Mcp;

[JsonSerializable(typeof(JsonSchema))]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
internal sealed partial class JsonSchemaJsonSerializerContext : JsonSerializerContext;
