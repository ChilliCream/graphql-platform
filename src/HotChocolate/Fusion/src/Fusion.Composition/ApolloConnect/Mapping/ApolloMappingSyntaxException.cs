namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// The exception that is thrown when an Apollo mapping text is not valid in the mapping
/// language of its connect version.
/// </summary>
internal sealed class ApolloMappingSyntaxException : Exception
{
    public ApolloMappingSyntaxException(string message, int position, int line, int column)
        : base(message)
    {
        Position = position;
        Line = line;
        Column = column;
    }

    /// <summary>
    /// Gets the offset in the mapping text at which the error was found.
    /// </summary>
    public int Position { get; }

    /// <summary>
    /// Gets the 1-based line at which the error was found.
    /// </summary>
    public int Line { get; }

    /// <summary>
    /// Gets the 1-based column at which the error was found.
    /// </summary>
    public int Column { get; }
}
