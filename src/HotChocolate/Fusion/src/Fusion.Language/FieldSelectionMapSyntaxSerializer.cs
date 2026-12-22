using System.Collections.Immutable;
using static HotChocolate.Fusion.Language.CharConstants;

namespace HotChocolate.Fusion.Language;

internal sealed class FieldSelectionMapSyntaxSerializer(SyntaxSerializerOptions options)
    : FieldSelectionMapSyntaxVisitor<ISyntaxWriter>
{
    private const string HexDigits = "0123456789ABCDEF";

    public void Serialize(IFieldSelectionMapSyntaxNode node, ISyntaxWriter writer)
    {
        Visit(node, writer);
    }

    protected override ISyntaxVisitorAction Enter(
        NameNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Value);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        PathNode node,
        ISyntaxWriter writer)
    {
        if (node.ContextName is not null)
        {
            writer.Write(Dollar);
            writer.Write(node.ContextName.Value);
        }

        if (node.TypeName is not null)
        {
            writer.Write(LeftAngleBracket);
            writer.Write(node.TypeName.Value);
            writer.Write(RightAngleBracket);
        }

        if (node.ContextName is not null || node.TypeName is not null)
        {
            writer.Write(Period);
        }

        Visit(node.PathSegment, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        PathSegmentNode node,
        ISyntaxWriter writer)
    {
        WriteName(node.FieldName.Value, node.IsFieldNameQuoted, writer);

        WriteArguments(node.Arguments, writer);

        if (node.TypeName is not null)
        {
            writer.Write(LeftAngleBracket);
            writer.Write(node.TypeName.Value);
            writer.Write(RightAngleBracket);
        }

        if (node.PathSegment is not null)
        {
            writer.Write(Period);
            Visit(node.PathSegment, writer);
        }

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        PathListValueSelectionNode node,
        ISyntaxWriter writer)
    {
        Visit(node.Path, writer);
        Visit(node.ListValueSelection, writer);
        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ListValueSelectionNode node,
        ISyntaxWriter writer)
    {
        writer.Write(LeftSquareBracket);
        Visit(node.ElementSelection, writer);
        writer.Write(RightSquareBracket);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        PathObjectValueSelectionNode node,
        ISyntaxWriter writer)
    {
        Visit(node.Path, writer);
        writer.Write(Period);
        Visit(node.ObjectValueSelection, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionCallNode node,
        ISyntaxWriter writer)
    {
        Visit(node.Receiver, writer);
        writer.Write("->");
        writer.Write(node.Name.Value);
        writer.Write(LeftParenthesis);

        if (node.Arguments.Length > 0)
        {
            Visit(node.Arguments[0], writer);

            for (var i = 1; i < node.Arguments.Length; i++)
            {
                writer.Write(", ");
                Visit(node.Arguments[i], writer);
            }
        }

        writer.Write(RightParenthesis);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionCallPathNode node,
        ISyntaxWriter writer)
    {
        Visit(node.Receiver, writer);
        writer.Write(Period);
        Visit(node.PathSegment, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionCallObjectValueSelectionNode node,
        ISyntaxWriter writer)
    {
        Visit(node.Receiver, writer);
        writer.Write(Period);
        Visit(node.ObjectValueSelection, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionCallListValueSelectionNode node,
        ISyntaxWriter writer)
    {
        Visit(node.Receiver, writer);
        Visit(node.ListValueSelection, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        LiteralValueSelectionNode node,
        ISyntaxWriter writer)
    {
        writer.Write(Dollar);
        writer.Write(LeftParenthesis);
        Visit(node.Value, writer);
        writer.Write(RightParenthesis);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        LambdaNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Parameter.Value);
        writer.Write(" => ");
        Visit(node.Body, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionArgumentListNode node,
        ISyntaxWriter writer)
    {
        writer.Write(LeftSquareBracket);

        if (node.Items.Length > 0)
        {
            Visit(node.Items[0], writer);

            for (var i = 1; i < node.Items.Length; i++)
            {
                writer.Write(", ");
                Visit(node.Items[i], writer);
            }
        }

        writer.Write(RightSquareBracket);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionArgumentObjectNode node,
        ISyntaxWriter writer)
    {
        writer.Write(LeftBrace);

        if (node.Fields.Length > 0)
        {
            writer.WriteSpace();

            Visit(node.Fields[0], writer);

            for (var i = 1; i < node.Fields.Length; i++)
            {
                writer.Write(", ");
                Visit(node.Fields[i], writer);
            }

            writer.WriteSpace();
        }

        writer.Write(RightBrace);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionArgumentObjectFieldNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Name.Value);
        writer.Write($"{Colon} ");
        Visit(node.Value, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ObjectValueSelectionNode node,
        ISyntaxWriter writer)
    {
        writer.Write(LeftBrace);
        WriteLineOrSpace(writer);

        writer.Indent();

        if (node.Fields.Length > 0)
        {
            Visit(node.Fields[0], writer);

            for (var i = 1; i < node.Fields.Length; i++)
            {
                WriteLineOrCommaSpace(writer);
                Visit(node.Fields[i], writer);
            }
        }

        writer.Unindent();

        WriteLineOrSpace(writer);
        writer.WriteIndent(options.Indented);
        writer.Write(RightBrace);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ObjectFieldSelectionNode node,
        ISyntaxWriter writer)
    {
        writer.WriteIndent(options.Indented);

        WriteName(node.Name.Value, node.IsNameQuoted, writer);

        WriteArguments(node.Arguments, writer);

        if (node.ValueSelection is not null)
        {
            writer.Write($"{Colon} ");
            Visit(node.ValueSelection, writer);
        }

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ChoiceValueSelectionNode node,
        ISyntaxWriter writer)
    {
        Visit(node.Branches[0], writer);

        for (var i = 1; i < node.Branches.Length; i++)
        {
            writer.Write($" {Pipe} ");
            Visit(node.Branches[i], writer);
        }

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        CoalesceValueSelectionNode node,
        ISyntaxWriter writer)
    {
        Visit(node.Branches[0], writer);

        for (var i = 1; i < node.Branches.Length; i++)
        {
            writer.Write(" ?? ");
            Visit(node.Branches[i], writer);
        }

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ArgumentNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Name.Value);
        writer.Write($"{Colon} ");
        Visit(node.Value, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ObjectFieldNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Name.Value);
        writer.Write($"{Colon} ");
        Visit(node.Value, writer);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        IntValueNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Value);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FloatValueNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Value);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        StringValueNode node,
        ISyntaxWriter writer)
    {
        // Mirrors SyntaxWriterExtensions.WriteStringValue in HotChocolate.Language.
        if (node.Block && CanPrintAsBlockString(node.Value, out var firstLineOnOpeningLine))
        {
            WriteBlockString(node.Value, firstLineOnOpeningLine, writer);
        }
        else
        {
            writer.Write(Quote);
            WriteEscapedString(node.Value, Quote, writer);
            writer.Write(Quote);
        }

        return Skip;
    }

    private static void WriteName(string value, bool isQuoted, ISyntaxWriter writer)
    {
        if (!isQuoted)
        {
            writer.Write(value);
            return;
        }

        writer.Write(SingleQuote);
        WriteEscapedString(value, SingleQuote, writer);
        writer.Write(SingleQuote);
    }

    private static bool CanPrintAsBlockString(string value, out bool firstLineOnOpeningLine)
    {
        firstLineOnOpeningLine = false;

        if (value.Length == 0)
        {
            return true;
        }

        var isSingleLine = true;
        var isBlankLine = true;
        var hasIndent = false;
        var hasUnindentedLine = false;

        foreach (var c in value)
        {
            switch (c)
            {
                case LineFeed:
                    if (isSingleLine && isBlankLine)
                    {
                        return false;
                    }

                    isSingleLine = false;
                    isBlankLine = true;
                    hasIndent = false;
                    break;

                case Space:
                case HorizontalTab:
                    hasIndent |= isBlankLine;
                    break;

                default:
                    if (c.IsControlCharacter())
                    {
                        return false;
                    }

                    hasUnindentedLine |= isBlankLine && !hasIndent;
                    isBlankLine = false;
                    break;
            }
        }

        if (isBlankLine)
        {
            return false;
        }

        if (hasUnindentedLine)
        {
            return true;
        }

        firstLineOnOpeningLine = isSingleLine;
        return isSingleLine;
    }

    private static void WriteBlockString(
        string value,
        bool firstLineOnOpeningLine,
        ISyntaxWriter writer)
    {
        writer.Write("\"\"\"");

        if (!firstLineOnOpeningLine)
        {
            writer.WriteLine();
            writer.WriteIndent();
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];

            if (c == LineFeed)
            {
                writer.WriteLine();
                writer.WriteIndent();
            }
            else if (c == Quote
                && i + 2 < value.Length
                && value[i + 1] == Quote
                && value[i + 2] == Quote)
            {
                writer.Write("\\\"\"\"");
                i += 2;
            }
            else
            {
                writer.Write(c);
            }
        }

        // A closing delimiter right after a quote or a backslash would be read as part of the value.
        if (!firstLineOnOpeningLine || value[^1] is Quote or Backslash)
        {
            writer.WriteLine();
            writer.WriteIndent();
        }

        writer.Write("\"\"\"");
    }

    private static void WriteEscapedString(string value, char quote, ISyntaxWriter writer)
    {
        foreach (var c in value)
        {
            if (c == quote)
            {
                writer.Write(Backslash);
                writer.Write(c);
                continue;
            }

            switch (c)
            {
                case Backslash:
                    writer.Write(Backslash);
                    writer.Write(Backslash);
                    break;

                case '\b':
                    writer.Write(Backslash);
                    writer.Write('b');
                    break;

                case '\f':
                    writer.Write(Backslash);
                    writer.Write('f');
                    break;

                case LineFeed:
                    writer.Write(Backslash);
                    writer.Write('n');
                    break;

                case Return:
                    writer.Write(Backslash);
                    writer.Write('r');
                    break;

                case HorizontalTab:
                    writer.Write(Backslash);
                    writer.Write('t');
                    break;

                default:
                    if (c.IsControlCharacter())
                    {
                        writer.Write("\\u00");
                        writer.Write(HexDigits[c >> 4]);
                        writer.Write(HexDigits[c & 0xF]);
                    }
                    else
                    {
                        writer.Write(c);
                    }
                    break;
            }
        }
    }

    protected override ISyntaxVisitorAction Enter(
        BooleanValueNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Value ? "true" : "false");

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        NullValueNode node,
        ISyntaxWriter writer)
    {
        writer.Write("null");

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        EnumValueNode node,
        ISyntaxWriter writer)
    {
        writer.Write(node.Value);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ListValueNode node,
        ISyntaxWriter writer)
    {
        writer.Write(LeftSquareBracket);

        if (node.Items.Length > 0)
        {
            Visit(node.Items[0], writer);

            for (var i = 1; i < node.Items.Length; i++)
            {
                writer.Write(", ");
                Visit(node.Items[i], writer);
            }
        }

        writer.Write(RightSquareBracket);

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ObjectValueNode node,
        ISyntaxWriter writer)
    {
        writer.Write(LeftBrace);

        if (node.Fields.Length > 0)
        {
            writer.WriteSpace();

            Visit(node.Fields[0], writer);

            for (var i = 1; i < node.Fields.Length; i++)
            {
                writer.Write(", ");
                Visit(node.Fields[i], writer);
            }

            writer.WriteSpace();
        }

        writer.Write(RightBrace);

        return Skip;
    }

    private void WriteArguments(
        ImmutableArray<ArgumentNode> arguments,
        ISyntaxWriter writer)
    {
        if (arguments.Length == 0)
        {
            return;
        }

        writer.Write(LeftParenthesis);

        Visit(arguments[0], writer);

        for (var i = 1; i < arguments.Length; i++)
        {
            writer.Write(", ");
            Visit(arguments[i], writer);
        }

        writer.Write(RightParenthesis);
    }

    private void WriteLineOrSpace(ISyntaxWriter writer)
    {
        if (options.Indented)
        {
            writer.WriteLine();
        }
        else
        {
            writer.WriteSpace();
        }
    }

    private void WriteLineOrCommaSpace(ISyntaxWriter writer)
    {
        if (options.Indented)
        {
            writer.WriteLine();
        }
        else
        {
            writer.Write(", ");
        }
    }
}
