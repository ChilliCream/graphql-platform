namespace HotChocolate.Serialization;

/// <summary>
/// Specifies a GraphQL specification edition for schema serialization.
/// </summary>
public enum GraphQLSpecVersion
{
    /// <summary>
    /// The GraphQL October 2021 specification edition (spec.graphql.org/October2021).
    /// </summary>
    October2021,

    /// <summary>
    /// The GraphQL September 2025 specification edition (spec.graphql.org/September2025).
    /// </summary>
    September2025,

    /// <summary>
    /// The GraphQL September 2026 specification edition (spec.graphql.org/September2026).
    /// </summary>
    September2026
}
