namespace HotChocolate.Fusion.Options;

/// <summary>
/// Configuration options for composing source schemas.
/// </summary>
public sealed class SchemaComposerOptions
{
    /// <summary>
    /// Compatibility options for Apollo Federation source schemas.
    /// </summary>
    public ApolloFederationCompatibilityOptions ApolloFederationCompatibility { get; init; } = new();

    /// <summary>
    /// Configuration options for each source schema.
    /// </summary>
    public Dictionary<string, SourceSchemaOptions> SourceSchemas { get; init; } = [];

    /// <summary>
    /// Configuration options for merging source schemas.
    /// </summary>
    public SourceSchemaMergerOptions Merger { get; init; } = new();

    /// <summary>
    /// Configuration options for validating the satisfiability of the composed schema.
    /// </summary>
    public SatisfiabilityOptions Satisfiability { get; init; } = new();

    /// <summary>
    /// The SDL of the router context definitions of the gateway, or <c>null</c> when the gateway
    /// defines none.
    /// </summary>
    public string? RouterContextSourceText { get; init; }
}
