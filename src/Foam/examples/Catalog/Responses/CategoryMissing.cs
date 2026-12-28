using System.Text.Json.Serialization;

namespace Catalog;

internal sealed record CategoryMissing(int CategoryId)
{
    [JsonPropertyOrder(-1)]
    public string Code => "category_not_found";
}
