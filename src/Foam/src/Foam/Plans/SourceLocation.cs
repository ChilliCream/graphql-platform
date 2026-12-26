namespace Foam;

/// <summary>
/// The mapped file path and one-based line and column of a plan element.
/// </summary>
public readonly record struct SourceLocation(string Path, int Line, int Column);
