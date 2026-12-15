namespace HotChocolate.Types;

/// <summary>
/// A type system member that has a schema coordinate.
/// </summary>
public interface ISchemaCoordinateProvider
{
    /// <summary>
    /// Gets the schema coordinate of the type system member.
    /// </summary>
    SchemaCoordinate Coordinate { get; }
}
