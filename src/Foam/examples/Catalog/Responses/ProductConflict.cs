using System.Text.Json.Serialization;

namespace Catalog;

internal sealed record ProductConflict(int ProductId)
{
    [JsonPropertyOrder(-1)]
    public string Code => "product_changed";
}
