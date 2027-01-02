using System.Text.Json.Serialization;

namespace Catalog;

internal sealed record ProductMissing(int ProductId)
{
    [JsonPropertyOrder(-1)]
    public string Code => "product_not_found";
}
