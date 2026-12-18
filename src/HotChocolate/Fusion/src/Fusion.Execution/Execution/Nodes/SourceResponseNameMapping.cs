using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HotChocolate.Fusion.Text;

namespace HotChocolate.Fusion.Execution.Nodes;

internal readonly struct SourceResponseNameMapping(
    string fieldName,
    string sourceResponseName,
    string responseName)
{
    private readonly byte[] _utf8SourceName = Utf8StringCache.GetJsonPropertyName(sourceResponseName);
    private readonly byte[] _utf8JsonPropertyName = Utf8StringCache.GetJsonPropertyName(responseName);

    public string FieldName { get; } = fieldName;

    public string SourceResponseName { get; } = sourceResponseName;

    public string ResponseName { get; } = responseName;

    public ReadOnlySpan<byte> SourceResponseNameUtf8 => GetName(_utf8SourceName);

    public ReadOnlySpan<byte> ResponseNameUtf8 => GetName(_utf8JsonPropertyName);

    private static ReadOnlySpan<byte> GetName(byte[] token)
        => MemoryMarshal.CreateReadOnlySpan(
            ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(token), 1),
            token.Length - Utf8StringCache.JsonPropertyNamePadding - 3);
}
