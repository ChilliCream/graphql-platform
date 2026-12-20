namespace StrawberryShake;

/// <summary>
/// Specifies the GraphQL request strategy.
/// </summary>
public enum RequestStrategy
{
    /// <summary>
    /// The full GraphQL query is send.
    /// </summary>
    Default,

    /// <summary>
    /// An ID is sent that represents the operation stored on the server.
    /// </summary>
    PersistedOperation
}
