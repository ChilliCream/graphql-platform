using System.Diagnostics.CodeAnalysis;

namespace HotChocolate.Execution.Relay;

internal static class NodeIdErrorHelper
{
    private const int MaxReportedValueLength = 128;

    /// <summary>
    /// Returns a node ID, or a part of one, as a node ID error reports it: the value itself when
    /// it is <c>null</c> or has at most 128 characters, and otherwise its first 128 characters,
    /// without splitting a surrogate pair, followed by <c>...</c>.
    /// </summary>
    [return: NotNullIfNotNull(nameof(value))]
    public static string? ShortenReportedValue(string? value)
    {
        if (value is null || value.Length <= MaxReportedValueLength)
        {
            return value;
        }

        var length = char.IsHighSurrogate(value[MaxReportedValueLength - 1])
            ? MaxReportedValueLength - 1
            : MaxReportedValueLength;

        return $"{value.AsSpan(0, length)}...";
    }
}
