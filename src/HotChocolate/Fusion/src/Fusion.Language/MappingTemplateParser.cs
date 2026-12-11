using System.Collections.Immutable;

namespace HotChocolate.Fusion.Language;

/// <summary>Parses text and value selections in a mapping template.</summary>
public static class MappingTemplateParser
{
    public static MappingTemplateNode Parse(string sourceText)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        var parts = ImmutableArray.CreateBuilder<object>();
        var position = 0;
        var line = 1;
        var lineStart = 0;

        while (position < sourceText.Length)
        {
            var start = position;
            var startLine = line;
            var startLineStart = lineStart;
            var expressionStart = sourceText.IndexOf('{', position);
            var end = expressionStart < 0 ? sourceText.Length : expressionStart;
            if (end > start)
            {
                parts.Add(new TemplateTextNode(
                    new Location(start, end, startLine, start - startLineStart + 1),
                    sourceText[start..end]));
            }

            Advance(end);
            if (expressionStart < 0)
            {
                break;
            }

            start = position;
            startLine = line;
            startLineStart = lineStart;
            var parser = new FieldSelectionMapParser(sourceText.AsSpan(), position, line, lineStart);
            var (node, next) = parser.ParseTemplateExpression();
            parts.Add(new TemplateExpressionNode(
                new Location(start, next, startLine, start - startLineStart + 1), node));
            Advance(next);
        }

        return new MappingTemplateNode(new Location(0, sourceText.Length, 1, 1), parts.ToImmutable());

        void Advance(int end)
        {
            while (position < end)
            {
                var c = sourceText[position++];
                if (c == '\r')
                {
                    if (position < end && sourceText[position] == '\n')
                    {
                        position++;
                    }

                    line++;
                    lineStart = position;
                }
                else if (c == '\n')
                {
                    line++;
                    lineStart = position;
                }
            }
        }
    }
}
