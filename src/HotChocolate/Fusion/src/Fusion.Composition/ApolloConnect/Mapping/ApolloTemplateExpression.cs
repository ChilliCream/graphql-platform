namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A template expression whose mapping node locations are relative to its expression text.
/// </summary>
internal sealed record ApolloTemplateExpression(
    int Start,
    int End,
    string Text,
    ApolloMappingDocumentNode Mapping)
    : ApolloTemplatePart(Start, End);
