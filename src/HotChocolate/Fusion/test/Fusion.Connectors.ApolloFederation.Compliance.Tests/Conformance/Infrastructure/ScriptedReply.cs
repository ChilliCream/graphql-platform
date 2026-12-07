using System.Text;

namespace HotChocolate.Fusion.Conformance;

/// <summary>
/// The HTTP response a scripted source writes verbatim.
/// </summary>
/// <param name="Body">The response body bytes.</param>
/// <param name="ContentType">The <c>Content-Type</c> header value.</param>
/// <param name="StatusCode">The HTTP status code.</param>
internal sealed record ScriptedReply(ReadOnlyMemory<byte> Body, string ContentType, int StatusCode)
{
    /// <summary>
    /// A <c>200</c> response of type <c>application/json</c> whose body is
    /// <paramref name="body"/> encoded as UTF-8.
    /// </summary>
    public static ScriptedReply Json(string body)
    {
        ArgumentNullException.ThrowIfNull(body);

        return new ScriptedReply(Encoding.UTF8.GetBytes(body), "application/json", 200);
    }
}
