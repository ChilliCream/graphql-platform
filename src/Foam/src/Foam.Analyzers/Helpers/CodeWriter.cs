using System.Text;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Writes generated code with four-space indentation and LF line endings.
/// </summary>
internal sealed class CodeWriter : IDisposable
{
    private StringBuilder? _text = SourceBufferPool.Rent();
    private int _indent;

    private StringBuilder Text => _text ?? throw new ObjectDisposedException(nameof(CodeWriter));

    public void StartLine() => Text.Append(' ', _indent * 4);

    public void Write(string text) => Text.Append(text);

    public void EndLine() => Text.Append('\n');

    public void Line(string text = "")
    {
        if (text.Length > 0)
        {
            StartLine();
            Write(text);
        }
        EndLine();
    }

    public void WriteSeparated(IEnumerable<string> items, string separator = ", ")
    {
        var first = true;
        foreach (var item in items)
        {
            if (!first)
            {
                Write(separator);
            }
            Write(item);
            first = false;
        }
    }

    public void Open(string header)
    {
        Line(header);
        OpenBlock();
    }

    public void OpenBlock()
    {
        Line("{");
        IncreaseIndent();
    }

    public void Close(string suffix = "")
    {
        DecreaseIndent();
        Line("}" + suffix);
    }

    public void IncreaseIndent() => _indent++;

    public void DecreaseIndent() => _indent--;

    public override string ToString() => Text.ToString();

    public void Dispose()
    {
        var text = _text;
        _text = null;
        if (text is not null)
        {
            SourceBufferPool.Return(text);
        }
    }
}
