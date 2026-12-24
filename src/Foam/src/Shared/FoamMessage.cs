using System;
using System.Text;

namespace Foam;

/// <summary>
/// Joins diagnostic message parts in the order used by the compiler and runtime.
/// </summary>
internal static class FoamMessage
{
    public static string Format(string what, string? found, string? fix, string? avoid, string? docs)
        => Format(what, found, fix, candidates: null, avoid, docs);

    public static string Format(
        string what,
        string? found,
        string? fix,
        string? candidates,
        string? avoid,
        string? docs)
    {
        var message = new StringBuilder();
        Append(message, what);
        Append(message, found);
        Append(message, fix);
        Append(message, candidates);
        Append(message, avoid);
        Append(message, docs);
        return message.ToString();
    }

    internal static string SingleLine(string text)
    {
        // Collapse multiline source and its indentation without changing spacing on the same line.
        var lineStart = 0;
        var lineEnd = text.IndexOfAny(s_lineBreaks);
        if (lineEnd < 0)
        {
            return text.Trim();
        }

        var result = new StringBuilder(text.Length);
        do
        {
            Append(result, text.Substring(lineStart, lineEnd - lineStart));
            lineStart = lineEnd + 1;
            lineEnd = text.IndexOfAny(s_lineBreaks, lineStart);
        } while (lineEnd >= 0);

        Append(result, text.Substring(lineStart));
        return result.ToString();
    }

    private static readonly char[] s_lineBreaks = ['\r', '\n', '\u0085', '\u2028', '\u2029'];

    private static void Append(StringBuilder message, string? part)
    {
        if (part is null || string.IsNullOrWhiteSpace(part))
        {
            return;
        }
        if (message.Length != 0)
        {
            message.Append(' ');
        }
        message.Append(part.IndexOfAny(s_lineBreaks) < 0 ? part.Trim() : SingleLine(part));
    }
}
