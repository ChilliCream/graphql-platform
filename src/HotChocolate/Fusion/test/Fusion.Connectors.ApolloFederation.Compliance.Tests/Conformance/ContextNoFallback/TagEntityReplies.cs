using System.Text;
using System.Text.Json;

namespace HotChocolate.Fusion.Conformance.ContextNoFallback;

/// <summary>
/// Answers the <c>_entities</c> requests of a source whose <c>Leaf.seen</c> field echoes its
/// <c>tag</c> argument.
/// </summary>
internal static class TagEntityReplies
{
    private const string Representations = "representations";

    /// <summary>
    /// Answers every representations variable of <paramref name="request"/> with
    /// <c>tag:{value}</c> for the tag variable that was sent next to it, <c>tag:null</c> for a
    /// null tag and <c>tag:absent</c> if the request left the tag variable out.
    /// </summary>
    public static string Answer(ScriptedRequest request)
    {
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("data");

            foreach (var variable in request.Variables!.Value.EnumerateObject())
            {
                if (!variable.Name.EndsWith(Representations, StringComparison.Ordinal))
                {
                    continue;
                }

                var prefix = variable.Name[..^Representations.Length];
                var tag = DescribeTag(request.Variables.Value, prefix);

                writer.WriteStartArray(prefix + "_entities");

                foreach (var _ in variable.Value.EnumerateArray())
                {
                    writer.WriteStartObject();
                    writer.WriteString("seen", tag);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string DescribeTag(JsonElement variables, string prefix)
    {
        foreach (var variable in variables.EnumerateObject())
        {
            if (variable.Name.StartsWith(prefix, StringComparison.Ordinal)
                && variable.Name.EndsWith("_tag", StringComparison.Ordinal))
            {
                return variable.Value.ValueKind is JsonValueKind.Null
                    ? "tag:null"
                    : "tag:" + variable.Value.GetString();
            }
        }

        return "tag:absent";
    }
}
