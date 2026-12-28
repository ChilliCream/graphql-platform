using System.Text.Json;
using System.Text.Json.Serialization;

namespace Foam.AspNetCore.AotTests;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Product))]
[JsonSerializable(typeof(ProductBody))]
[JsonSerializable(typeof(CountBody))]
[JsonSerializable(typeof(int))]
internal sealed partial class EndpointJsonContext : JsonSerializerContext;
