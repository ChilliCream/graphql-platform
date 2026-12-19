
namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// An application of the <c>@connect</c> directive. A property is <c>null</c> when the argument
/// is not set.
/// </summary>
/// <param name="Coordinate">
/// The coordinate of the field or type that the directive is applied to.
/// </param>
/// <param name="Source">
/// The name of the <c>@source</c> the connector refers to.
/// </param>
/// <param name="Id">
/// The identifier of the connector.
/// </param>
/// <param name="Http">
/// The <c>http</c> argument.
/// </param>
/// <param name="Batch">
/// The <c>batch</c> argument.
/// </param>
/// <param name="Errors">
/// The <c>errors</c> argument.
/// </param>
/// <param name="Selection">
/// The mapping of the <c>selection</c> argument.
/// </param>
/// <param name="Entity">
/// The <c>entity</c> argument, which is <c>false</c> when it is not set.
/// </param>
/// <param name="IsSuccess">
/// The mapping of the <c>isSuccess</c> argument.
/// </param>
/// <param name="EntitySpecified">
/// Whether the application explicitly sets <c>entity</c>.
/// </param>
internal sealed record ConnectApplication(
    SchemaCoordinate Coordinate,
    string? Source,
    string? Id,
    ConnectHttp? Http,
    ConnectBatch? Batch,
    ConnectErrors? Errors,
    string? Selection,
    bool Entity,
    string? IsSuccess,
    bool EntitySpecified);
