using System.Text.Json.Serialization;

namespace Catalog;

internal sealed record ProductReadOnly(int ProductId)
{
    [JsonPropertyOrder(-1)]
    public string Code => "access_denied";
}
