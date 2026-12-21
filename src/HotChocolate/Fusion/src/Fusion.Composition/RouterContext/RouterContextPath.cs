namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// Validates the paths of the router context binding directives.
/// </summary>
internal static class RouterContextPath
{
    /// <summary>
    /// Determines whether the path is <c>$</c> alone, which addresses the whole root, or <c>$</c>
    /// followed by one or more <c>.name</c> segments. A segment is either a plain name or a name
    /// in single or double quotes that can escape its quote character and <c>\</c> with a
    /// backslash. Functions, wildcards and indexes are not valid.
    /// </summary>
    public static bool IsValid(string path)
    {
        if (path.Length < 1 || path[0] != '$')
        {
            return false;
        }

        var position = 1;

        while (position < path.Length)
        {
            if (path[position] != '.')
            {
                return false;
            }

            position++;

            if (position >= path.Length)
            {
                return false;
            }

            position = path[position] is '"' or '\''
                ? SkipQuotedSegment(path, position)
                : SkipPlainSegment(path, position);

            if (position < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static int SkipPlainSegment(string path, int position)
    {
        if (!IsNameStart(path[position]))
        {
            return -1;
        }

        position++;

        while (position < path.Length && IsNamePart(path[position]))
        {
            position++;
        }

        return position;
    }

    private static int SkipQuotedSegment(string path, int position)
    {
        var quote = path[position];

        // Skip the opening quote.
        position++;

        var length = 0;

        while (position < path.Length)
        {
            var current = path[position];

            if (current == quote)
            {
                return length > 0 ? position + 1 : -1;
            }

            if (current == '\\')
            {
                if (position + 1 >= path.Length)
                {
                    return -1;
                }

                var escaped = path[position + 1];

                if (escaped != quote && escaped != '\\')
                {
                    return -1;
                }

                position++;
            }

            position++;
            length++;
        }

        return -1;
    }

    private static bool IsNameStart(char c) => c == '_' || char.IsAsciiLetter(c);

    private static bool IsNamePart(char c) => c is '_' or '-' || char.IsAsciiLetterOrDigit(c);
}
