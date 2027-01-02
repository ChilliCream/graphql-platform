using System.Text.Json.Serialization;

namespace Catalog;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProductInput(string? Name, int CategoryId);
