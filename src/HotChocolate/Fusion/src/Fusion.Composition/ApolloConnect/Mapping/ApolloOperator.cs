namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// A binary operator of the Apollo mapping language.
/// </summary>
internal enum ApolloOperator
{
    /// <summary>
    /// The operator <c>??</c>, which takes the first operand that is neither missing nor null.
    /// </summary>
    NullishCoalescing,

    /// <summary>
    /// The operator <c>?!</c>, which takes the first operand that is not missing.
    /// </summary>
    MissingCoalescing
}
