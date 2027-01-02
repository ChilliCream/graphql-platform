using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// Stores source coordinates without retaining a syntax tree.
/// </summary>
internal readonly record struct LocationInfo
{
    public string Path { get; }

    public TextSpan Span { get; }

    public LinePositionSpan Lines { get; }

    public int Line { get; private init; }

    public int Column { get; private init; }

    private string? MappedPath { get; init; }

    public LocationInfo(string path, TextSpan span, LinePositionSpan lines)
    {
        Path = path;
        Span = span;
        Lines = lines;
    }

    private LocationInfo(string path, int line, int column)
    {
        Path = path;
        Line = line;
        Column = column;
    }

    // The emitter depends on the mapped coordinates, not the physical span.
    public LocationInfo? Mapped => MappedPath is { } path ? new(path, Line, Column) : null;

    public Location ToLocation() => Path is null ? Location.None : Location.Create(Path, Span, Lines);

    public static LocationInfo At(Location location)
    {
        if (location == Location.None)
        {
            return default;
        }

        var lines = location.GetLineSpan();
        return new(location.SourceTree?.FilePath ?? lines.Path, location.SourceSpan, lines.Span);
    }

    public static LocationInfo AtPlanSite(Location location)
    {
        var physical = At(location);
        return ReadMapped(location) is { } mapped
            ? physical with { MappedPath = mapped.Path, Line = mapped.Line, Column = mapped.Column }
            : physical;
    }

    public static LocationInfo? ReadMapped(Location location)
    {
        var mapped = location.GetMappedLineSpan();
        var path = mapped.Path;
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var separator = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        if (separator < 0 && path.Length > 1 && path[1] == ':' && char.IsLetter(path[0]))
        {
            separator = 1;
        }
        return separator == path.Length - 1
            ? null
            : new(
                path.Substring(separator + 1),
                mapped.StartLinePosition.Line + 1,
                mapped.StartLinePosition.Character + 1);
    }
}
