#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text;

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

    /// <summary>
    /// Returns a list of node IDs as a node ID error reports it: the IDs joined with <c>, </c>
    /// and shortened like <see cref="ShortenReportedValue"/>, where the joined text is built only
    /// as far as the shortened text needs.
    /// </summary>
    public static string ShortenReportedValues(IEnumerable<string?> values)
    {
        var joined = new StringBuilder();
        var isFirst = true;

        foreach (var value in values)
        {
            if (!isFirst)
            {
                joined.Append(", ");
            }

            isFirst = false;

            if (value is not null)
            {
                joined.Append(value, 0, Math.Min(value.Length, _maxReportedValueLength + 1));
            }

            if (joined.Length > _maxReportedValueLength)
            {
                break;
            }
        }

        return ShortenReportedValue(joined.ToString());
    }
}
