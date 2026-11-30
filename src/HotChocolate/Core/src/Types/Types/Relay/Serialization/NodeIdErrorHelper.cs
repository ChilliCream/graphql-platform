#nullable enable

using System.Diagnostics.CodeAnalysis;

namespace HotChocolate.Types.Relay;

internal static class NodeIdErrorHelper
{
    private const int _maxReportedValueLength = 128;

    /// <summary>
    /// Returns a node ID, or a part of one, as a node ID error reports it: the value itself when
    /// it is <c>null</c> or has at most 128 characters, and otherwise its first 128 characters,
    /// without splitting a surrogate pair, followed by <c>...</c>.
    /// </summary>
    [return: NotNullIfNotNull(nameof(value))]
    public static string? ShortenReportedValue(string? value)
    {
        if (value is null || value.Length <= _maxReportedValueLength)
        {
            return value;
        }

        var length = char.IsHighSurrogate(value[_maxReportedValueLength - 1])
            ? _maxReportedValueLength - 1
            : _maxReportedValueLength;

        return $"{value.Substring(0, length)}...";
    }
}
