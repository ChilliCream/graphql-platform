namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// A mapping's source text and parsed syntax.
/// </summary>
public sealed record ConnectorMapping<T>(string Text, T Syntax);
