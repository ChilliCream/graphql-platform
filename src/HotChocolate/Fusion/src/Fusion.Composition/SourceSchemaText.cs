namespace HotChocolate.Fusion;

/// <summary>
/// Represents a <em>source schema</em> (GraphQL Federation §2) identified by a name
/// and its SDL as raw text (unparsed).
/// See: https://graphql.github.io/graphql-federation-spec/draft/#2
/// </summary>
internal readonly record struct SourceSchemaText(
    string Name,
    string SourceText,
    string? ExtensionsSourceText = null);
