using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A template part with a start offset and an exclusive end offset in the template text.
/// </summary>
internal abstract record ApolloTemplatePart(int Start, int End);

internal sealed record ApolloTemplateLiteral(int Start, int End, string Text)
    : ApolloTemplatePart(Start, End);

/// <summary>
/// A template expression whose mapping node locations are relative to its expression text.
/// </summary>
internal sealed record ApolloTemplateExpression(
    int Start,
    int End,
    string Text,
    ApolloMappingDocumentNode Mapping)
    : ApolloTemplatePart(Start, End);

internal static class ApolloTemplateParser
{
    public static ImmutableArray<ApolloTemplatePart> Parse(string text, ConnectVersion version)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (version is not (ConnectVersion.V02 or ConnectVersion.V03 or ConnectVersion.V04))
        {
            throw ThrowHelper.MappingVersionNotSupported(version);
        }

        var parts = ImmutableArray.CreateBuilder<ApolloTemplatePart>();
        var reader = new ApolloMappingReader(text);
        var literalStart = 0;

        while (!reader.IsEnd)
        {
            if (reader.Current != '{')
            {
                reader.Position++;
                continue;
            }

            var start = reader.Position;
            if (start > literalStart)
            {
                parts.Add(new ApolloTemplateLiteral(literalStart, start, text[literalStart..start]));
            }

            reader.Position++;
            var expressionStart = reader.Position;
            var depth = 1;
            var inComment = false;

            while (!reader.IsEnd && depth > 0)
            {
                if (!inComment && reader.Current is '\'' or '"')
                {
                    reader.TryReadString(out _);
                }
                else
                {
                    if (reader.Current == '#')
                    {
                        inComment = true;
                    }
                    else if (reader.Current == '\n')
                    {
                        inComment = false;
                    }

                    if (reader.Current == '{')
                    {
                        depth++;
                    }
                    else if (reader.Current == '}')
                    {
                        depth--;
                    }

                    reader.Position++;
                }
            }

            if (depth != 0)
            {
                throw ThrowHelper.Expected(reader, start, "'}'");
            }

            var expressionText = text[expressionStart..(reader.Position - 1)];
            ApolloMappingDocumentNode mapping;
            try
            {
                mapping = ApolloMappingParser.Parse(expressionText, version);
            }
            catch (ApolloMappingSyntaxException ex)
            {
                throw ApolloTemplateSyntaxError(reader, expressionStart + ex.Position, ex.Message);
            }

            if (mapping.Selection is { Items.IsEmpty: true })
            {
                throw ThrowHelper.Expected(reader, expressionStart, "an expression");
            }

            parts.Add(new ApolloTemplateExpression(start, reader.Position, expressionText, mapping));
            literalStart = reader.Position;
        }

        if (literalStart < text.Length)
        {
            parts.Add(new ApolloTemplateLiteral(literalStart, text.Length, text[literalStart..]));
        }

        return parts.ToImmutable();
    }

    private static ApolloMappingSyntaxException ApolloTemplateSyntaxError(
        ApolloMappingReader reader,
        int position,
        string message)
    {
        var (line, column) = reader.GetLineAndColumn(position);
        return new ApolloMappingSyntaxException(message, position, line, column);
    }
}
