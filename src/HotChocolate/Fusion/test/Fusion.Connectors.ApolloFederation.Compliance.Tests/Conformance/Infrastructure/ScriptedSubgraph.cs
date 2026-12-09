using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace HotChocolate.Fusion.Conformance;

/// <summary>
/// Hosts a source whose replies a test scripts byte for byte.
/// </summary>
internal static class ScriptedSubgraph
{
    private const string SdlProbe = "{ _service { sdl } }";

    /// <summary>
    /// Starts a source named <paramref name="name"/> that answers the SDL probe
    /// with <paramref name="sdl"/> and every other request with the result of
    /// <paramref name="reply"/>, written unchanged.
    /// </summary>
    public static async Task<SubgraphHost> BuildAsync(
        string name,
        [StringSyntax("GraphQL")] string sdl,
        Func<ScriptedRequest, ScriptedReply> reply)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(sdl);
        ArgumentNullException.ThrowIfNull(reply);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        var app = builder.Build();
        var sdlReply = ScriptedReply.Json(WriteSdlResponse(sdl));

        app.MapPost("/graphql", async context =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var request = ScriptedRequest.Parse(await reader.ReadToEndAsync());

            var scripted = string.Equals(request.Query, SdlProbe, StringComparison.Ordinal)
                ? sdlReply
                : reply(request);

            context.Response.StatusCode = scripted.StatusCode;
            context.Response.ContentType = scripted.ContentType;
            await context.Response.Body.WriteAsync(scripted.Body, context.RequestAborted);
        });

        await app.StartAsync();

        return new SubgraphHost(name, app);
    }

    private static string WriteSdlResponse(string sdl)
    {
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("data");
            writer.WriteStartObject("_service");
            writer.WriteString("sdl", sdl);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
