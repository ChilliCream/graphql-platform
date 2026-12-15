using System.Text;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// Reads the lexical elements of an Apollo mapping text: trivia, identifiers, strings and
/// numbers.
/// </summary>
internal ref struct ApolloMappingReader
{
    private readonly ReadOnlySpan<char> _text;
    private readonly int[] _lineStarts;

    public ApolloMappingReader(ReadOnlySpan<char> text)
    {
        _text = text;
        _lineStarts = GetLineStarts(text);
    }

    /// <summary>
    /// Gets or sets the offset of the next character to read.
    /// </summary>
    public int Position { get; set; }

    /// <summary>
    /// Gets the length of the mapping text.
    /// </summary>
    public readonly int Length => _text.Length;

    /// <summary>
    /// Gets a value indicating whether the whole text has been read.
    /// </summary>
    public readonly bool IsEnd => Position >= _text.Length;

    /// <summary>
    /// Gets the next character, or <c>'\0'</c> at the end of the text.
    /// </summary>
    public readonly char Current => Position < _text.Length ? _text[Position] : '\0';

    /// <summary>
    /// Gets a value indicating whether the given offset is at or after the end of the text.
    /// </summary>
    public readonly bool IsEndAt(int position) => position >= _text.Length;

    /// <summary>
    /// Gets the character at the given offset, or <c>'\0'</c> outside the text.
    /// </summary>
    public readonly char CharAt(int position)
        => position >= 0 && position < _text.Length ? _text[position] : '\0';

    /// <summary>
    /// Gets a value indicating whether the text continues with <paramref name="token"/>.
    /// </summary>
    public readonly bool IsAt(string token)
        => _text[Position..].StartsWith(token, StringComparison.Ordinal);

    /// <summary>
    /// Reads <paramref name="token"/> when the text continues with it.
    /// </summary>
    public bool TryRead(string token)
    {
        if (!IsAt(token))
        {
            return false;
        }

        Position += token.Length;
        return true;
    }

    /// <summary>
    /// Skips spaces, tabs, line breaks and <c>#</c> comments.
    /// </summary>
    /// <returns>
    /// <c>true</c> when at least one character was skipped.
    /// </returns>
    public bool SkipTrivia()
    {
        var start = Position;

        while (Position < _text.Length)
        {
            var c = _text[Position];

            if (c is ' ' or '\t' or '\r' or '\n')
            {
                Position++;
            }
            else if (c == '#')
            {
                while (Position < _text.Length && _text[Position] != '\n')
                {
                    Position++;
                }

                if (Position < _text.Length)
                {
                    Position++;
                }
            }
            else
            {
                break;
            }
        }

        return Position > start;
    }

    /// <summary>
    /// Reads an identifier: an ASCII letter or underscore followed by ASCII letters, digits
    /// and underscores.
    /// </summary>
    public bool TryReadIdentifier(out string identifier)
    {
        if (!IsIdentifierStart(Current))
        {
            identifier = string.Empty;
            return false;
        }

        var start = Position;
        Position++;

        while (IsIdentifierPart(Current))
        {
            Position++;
        }

        identifier = _text[start..Position].ToString();
        return true;
    }

    /// <summary>
    /// Reads a string enclosed in single or double quotes. A backslash escapes the next
    /// character, and <c>\n</c> stands for a line feed.
    /// </summary>
    /// <exception cref="ApolloMappingSyntaxException">
    /// The string is not terminated.
    /// </exception>
    public bool TryReadString(out string value)
    {
        var quote = Current;

        if (quote is not ('"' or '\''))
        {
            value = string.Empty;
            return false;
        }

        var start = Position;
        var builder = new StringBuilder();
        Position++;

        while (Position < _text.Length)
        {
            var c = _text[Position];

            if (c == quote)
            {
                Position++;
                value = builder.ToString();
                return true;
            }

            if (c == '\\')
            {
                Position++;

                if (Position >= _text.Length)
                {
                    break;
                }

                var escaped = _text[Position];
                builder.Append(escaped == 'n' ? '\n' : escaped);
                Position++;
                continue;
            }

            builder.Append(c);
            Position++;
        }

        throw ThrowHelper.UnterminatedString(this, start);
    }

    /// <summary>
    /// Reads a number: an optional minus, then digits with an optional fraction, or a dot with
    /// digits. A dot without fraction digits is left unread when a key follows it.
    /// </summary>
    /// <param name="value">
    /// The number in canonical form, for example <c>0.5</c> for <c>.5</c> and <c>1.0</c> for
    /// <c>1.</c>.
    /// </param>
    public bool TryReadNumber(out string value)
    {
        var start = Position;
        var negative = false;

        if (Current == '-')
        {
            negative = true;
            Position++;
            SkipTrivia();
        }

        var integer = ReadDigits();
        string? fraction = null;

        if (integer.Length > 0)
        {
            var afterInteger = Position;
            SkipTrivia();

            if (Current == '.')
            {
                Position++;
                var afterDot = Position;
                SkipTrivia();
                var digits = ReadDigits();

                if (digits.Length > 0)
                {
                    fraction = digits.ToString();
                }
                else if (IsKeyStart(Current))
                {
                    Position = afterInteger;
                }
                else
                {
                    Position = afterDot;
                    fraction = string.Empty;
                }
            }
            else
            {
                Position = afterInteger;
            }
        }
        else if (Current == '.')
        {
            Position++;
            SkipTrivia();
            var digits = ReadDigits();

            if (digits.Length == 0)
            {
                Position = start;
                value = string.Empty;
                return false;
            }

            fraction = digits.ToString();
        }
        else
        {
            Position = start;
            value = string.Empty;
            return false;
        }

        value = FormatNumber(negative, integer, fraction);
        return true;
    }

    /// <summary>
    /// Gets the 1-based line and column of an offset in the text.
    /// </summary>
    public readonly (int Line, int Column) GetLineAndColumn(int position)
    {
        var index = Array.BinarySearch(_lineStarts, position);

        if (index < 0)
        {
            index = ~index - 1;
        }

        return (index + 1, position - _lineStarts[index] + 1);
    }

    /// <summary>
    /// Creates the location of a node that starts at <paramref name="start"/> and ends at the
    /// current position.
    /// </summary>
    public readonly ApolloMappingLocation CreateLocation(int start)
    {
        var (line, column) = GetLineAndColumn(start);
        return new ApolloMappingLocation(start, Position, line, column);
    }

    /// <summary>
    /// Gets a value indicating whether the character can continue an identifier.
    /// </summary>
    public static bool IsIdentifierPart(char c)
        => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';

    private static bool IsIdentifierStart(char c)
        => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_';

    private static bool IsKeyStart(char c)
        => IsIdentifierStart(c) || c is '"' or '\'';

    private ReadOnlySpan<char> ReadDigits()
    {
        var start = Position;

        while (Current is >= '0' and <= '9')
        {
            Position++;
        }

        return _text[start..Position];
    }

    private static string FormatNumber(bool negative, ReadOnlySpan<char> integer, string? fraction)
    {
        integer = integer.TrimStart('0');

        var builder = new StringBuilder();

        if (negative)
        {
            builder.Append('-');
        }

        if (integer.Length == 0)
        {
            builder.Append('0');
        }
        else
        {
            builder.Append(integer);
        }

        if (fraction is not null)
        {
            builder.Append('.');
            builder.Append(fraction.Length == 0 ? "0" : fraction);
        }

        return builder.ToString();
    }

    private static int[] GetLineStarts(ReadOnlySpan<char> text)
    {
        var lineStarts = new List<int> { 0 };

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (c == '\n' || (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                lineStarts.Add(i + 1);
            }
        }

        return [.. lineStarts];
    }
}
