using System.Buffers;
using System.Text;
using System.Text.Json;
using HotChocolate.AspNetCore.Utilities;

namespace HotChocolate.AspNetCore.Parsers;

/// <summary>
/// Reads the <c>map</c> field of a multipart request.
/// </summary>
internal static class FileMapReader
{
    /// <summary>
    /// Reads <paramref name="json"/> as an object that maps each file key to an array of variable paths.
    /// </summary>
    /// <param name="json">The JSON text of the <c>map</c> field.</param>
    /// <param name="maxFileKeys">The maximum number of file keys, repeated keys included.</param>
    /// <param name="maxPaths">The maximum number of paths across all file keys.</param>
    /// <returns>
    /// The paths by file key, or <c>null</c> when <paramref name="json"/> is the JSON literal <c>null</c>.
    /// </returns>
    /// <exception cref="GraphQLRequestException">
    /// <paramref name="json"/> is not an object of path arrays, or it has more than
    /// <paramref name="maxFileKeys"/> file keys or more than <paramref name="maxPaths"/> paths.
    /// </exception>
    public static Dictionary<string, string[]>? Read(string json, int maxFileKeys, int maxPaths)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(json));

        try
        {
            var length = Encoding.UTF8.GetBytes(json, buffer);
            var reader = new Utf8JsonReader(buffer.AsSpan(0, length));
            return ReadMap(ref reader, maxFileKeys, maxPaths);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw ThrowHelper.HttpMultipartMiddleware_InvalidMapJson();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void EnsureEnd(ref Utf8JsonReader reader)
    {
        if (reader.Read())
        {
            throw ThrowHelper.HttpMultipartMiddleware_InvalidMapJson();
        }
    }

    private static Dictionary<string, string[]>? ReadMap(
        ref Utf8JsonReader reader,
        int maxFileKeys,
        int maxPaths)
    {
        reader.Read();

        if (reader.TokenType is JsonTokenType.Null)
        {
            EnsureEnd(ref reader);
            return null;
        }

        if (reader.TokenType is not JsonTokenType.StartObject)
        {
            throw ThrowHelper.HttpMultipartMiddleware_InvalidMapJson();
        }

        var map = new Dictionary<string, string[]>();
        var fileKeyCount = 0;
        var pathCount = 0;

        while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
        {
            if (++fileKeyCount > maxFileKeys)
            {
                throw ThrowHelper.HttpMultipartMiddleware_Invalid_Form(
                    ThrowHelper.MultipartFormReader_ValueCountLimitExceeded(maxFileKeys));
            }

            var fileKey = reader.GetString()!;
            reader.Read();

            map[fileKey] = reader.TokenType switch
            {
                JsonTokenType.StartArray => ReadPaths(ref reader, ref pathCount, maxPaths),
                JsonTokenType.Null => null!,
                _ => throw ThrowHelper.HttpMultipartMiddleware_InvalidMapJson()
            };
        }

        EnsureEnd(ref reader);
        return map;
    }

    private static string[] ReadPaths(ref Utf8JsonReader reader, ref int pathCount, int maxPaths)
    {
        var paths = new List<string>();

        while (reader.Read() && reader.TokenType is not JsonTokenType.EndArray)
        {
            if (++pathCount > maxPaths)
            {
                throw ThrowHelper.HttpMultipartMiddleware_Invalid_Form(
                    ThrowHelper.MultipartFormReader_ValueCountLimitExceeded(maxPaths));
            }

            paths.Add(
                reader.TokenType switch
                {
                    JsonTokenType.String => reader.GetString()!,
                    JsonTokenType.Null => null!,
                    _ => throw ThrowHelper.HttpMultipartMiddleware_InvalidMapJson()
                });
        }

        return [.. paths];
    }
}
