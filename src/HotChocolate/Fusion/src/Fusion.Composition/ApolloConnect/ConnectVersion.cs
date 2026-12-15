namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// The version of the Apollo connect specification that a schema links. The version
/// <c>v0.1</c> is read as <see cref="V02"/>.
/// </summary>
internal enum ConnectVersion
{
    /// <summary>
    /// The connect specification <c>v0.2</c>, which is also what a <c>v0.1</c> link resolves to.
    /// </summary>
    V02,

    /// <summary>
    /// The connect specification <c>v0.3</c>.
    /// </summary>
    V03,

    /// <summary>
    /// The connect specification <c>v0.4</c>.
    /// </summary>
    V04
}
