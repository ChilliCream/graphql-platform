using System.Text;

namespace HotChocolate.Language;

internal static class StringHelper
{
    public static readonly UTF8Encoding UTF8Encoding = new();

    public static void TrimStringToken(
        ref ReadOnlySpan<byte> data)
    {
        var position = 0;
        var temp = GetLeadingWhitespace(in data, ref position);

        if (data.Length >= temp)
        {
            data = data.Slice(temp);
        }

        temp = GetTrailingWhitespace(in data);

        if (temp == data.Length)
        {
            data = data.Slice(0, temp);
        }
    }

    public static void TrimBlockStringToken(
        in ReadOnlySpan<byte> data,
        ref Span<byte> trimmedData)
    {
        // BlockStringValue from the GraphQL specification, applied to the unescaped raw value.
        var commonIndent = int.MaxValue;
        var firstLine = -1;
        var lastLine = -1;
        var line = 0;
        var position = 0;

        while (position < data.Length)
        {
            var indent = GetLeadingWhitespace(in data, ref position);
            var isBlank = GoToNextLine(in data, ref position) == 0;

            if (!isBlank)
            {
                if (line > 0 && indent < commonIndent)
                {
                    commonIndent = indent;
                }

                if (firstLine == -1)
                {
                    firstLine = line;
                }

                lastLine = line;
            }

            line++;
        }

        var written = 0;
        position = 0;

        for (line = 0; line <= lastLine; line++)
        {
            var start = position;
            var length = GoToNextLine(in data, ref position);

            if (line < firstLine)
            {
                continue;
            }

            var content = data.Slice(start, length);

            if (line > 0)
            {
                content = content.Slice(Math.Min(commonIndent, content.Length));
            }

            if (line > firstLine)
            {
                trimmedData[written++] = GraphQLCharacters.LineFeed;
            }

            content.CopyTo(trimmedData.Slice(written));
            written += content.Length;
        }

        trimmedData = trimmedData.Slice(0, written);
    }

    private static int GetLeadingWhitespace(
        in ReadOnlySpan<byte> chunk,
        ref int position)
    {
        var i = 0;
        while (position < chunk.Length
            && (chunk[position] == GraphQLCharacters.Space
                || chunk[position] == GraphQLCharacters.HorizontalTab))
        {
            i++;
            position++;
        }
        return i;
    }

    private static int GetTrailingWhitespace(
        in ReadOnlySpan<byte> chunk)
    {
        var position = chunk.Length - 1;
        while (position > 0
            && (chunk[position] == GraphQLCharacters.Space
                || chunk[position] == GraphQLCharacters.HorizontalTab))
        {
            position--;
        }
        return position;
    }

    private static int GoToNextLine(
        in ReadOnlySpan<byte> data,
        ref int position)
    {
        var i = 0;
        while (position < data.Length)
        {
            if (data[position] == GraphQLCharacters.LineFeed)
            {
                position++;
                break;
            }

            if (data[position] == GraphQLCharacters.Return)
            {
                var next = position + 1;
                if (next < data.Length
                    && data[next] == GraphQLCharacters.LineFeed)
                {
                    position = next;
                }
                position++;
                break;
            }

            position++;
            i++;
        }
        return i;
    }
}
