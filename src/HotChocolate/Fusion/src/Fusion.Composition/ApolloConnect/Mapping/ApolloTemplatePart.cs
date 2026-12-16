namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A template part with a start offset and an exclusive end offset in the template text.
/// </summary>
internal abstract record ApolloTemplatePart(int Start, int End);
