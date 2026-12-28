using System.Text.Json;
using System.Text.Json.Serialization;
using Foam.HostingFixtures.Domain;

namespace Foam.AspNetCore.AotTests;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Product))]
[JsonSerializable(typeof(ProductBody))]
[JsonSerializable(typeof(CountBody))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(ProductNotFound))]
[JsonSerializable(typeof(ProductChanged))]
[JsonSerializable(typeof(SupplierNotFound))]
internal sealed partial class EndpointJsonContext : JsonSerializerContext;
