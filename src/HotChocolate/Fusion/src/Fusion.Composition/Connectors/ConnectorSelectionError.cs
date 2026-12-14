namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// A syntax error of a field selection map.
/// </summary>
/// <param name="Message">
/// The message of the parser.
/// </param>
/// <param name="Position">
/// The zero-based character position of the error in the text.
/// </param>
/// <param name="Line">
/// The line of the error.
/// </param>
/// <param name="Column">
/// The column of the error.
/// </param>
internal sealed record ConnectorSelectionError(string Message, int Position, int Line, int Column);
