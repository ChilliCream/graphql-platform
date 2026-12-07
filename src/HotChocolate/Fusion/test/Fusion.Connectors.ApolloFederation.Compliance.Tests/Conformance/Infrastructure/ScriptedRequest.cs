using System.Text.Json;

namespace HotChocolate.Fusion.Conformance;

/// <summary>
/// A request the gateway sent to a scripted source.
/// </summary>
internal sealed class ScriptedRequest
{
    private ScriptedRequest(string body, string? query, JsonElement? variables)
    {
        Body = body;
        Query = query;
        Variables = variables;
    }

    /// <summary>
    /// The raw request body.
    /// </summary>
    public string Body { get; }

    /// <summary>
    /// The <c>query</c> member when the body is one JSON object, otherwise <see langword="null"/>.
    /// </summary>
    public string? Query { get; }

    /// <summary>
    /// The <c>variables</c> member when the body is one JSON object that has one,
    /// otherwise <see langword="null"/>.
    /// </summary>
    public JsonElement? Variables { get; }

    /// <summary>
    /// Reads the <c>query</c> and <c>variables</c> members of <paramref name="body"/>
    /// when it is one JSON object.
    /// </summary>
    public static ScriptedRequest Parse(string body)
    {
        ArgumentNullException.ThrowIfNull(body);

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ScriptedRequest(body, null, null);
            }

            string? query = null;
            JsonElement? variables = null;

            if (root.TryGetProperty("query", out var queryElement)
                && queryElement.ValueKind == JsonValueKind.String)
            {
                query = queryElement.GetString();
            }

            if (root.TryGetProperty("variables", out var variablesElement))
            {
                variables = variablesElement.Clone();
            }

            return new ScriptedRequest(body, query, variables);
        }
        catch (JsonException)
        {
            return new ScriptedRequest(body, null, null);
        }
    }
}
