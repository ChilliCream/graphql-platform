namespace HotChocolate.Types.Relay;

/// <summary>
/// Represents the relay node ID serializer.
/// </summary>
public interface INodeIdSerializer
{
    /// <summary>
    /// Formats the internal ID to a relay ID.
    /// </summary>
    /// <param name="typeName">
    /// The name of the type for which the ID is formatted.
    /// </param>
    /// <param name="internalId">
    /// The internal ID that shall be formatted.
    /// </param>
    /// <returns>
    /// Returns the formatted relay ID.
    /// </returns>
    string Format(string typeName, object internalId);

    /// <summary>
    /// Parses the relay ID to an internal ID.
    /// </summary>
    /// <param name="formattedId">
    /// The relay ID that shall be parsed.
    /// </param>
    /// <param name="runtimeTypeLookup">
    /// The runtime type lookup that is used to resolve the runtime type of the encoded ID.
    /// </param>
    /// <returns>
    /// Returns the parsed internal ID.
    /// </returns>
    NodeId Parse(string formattedId, INodeIdRuntimeTypeLookup runtimeTypeLookup);

    /// <summary>
    /// Parses the relay ID to an internal ID.
    /// </summary>
    /// <param name="formattedId">
    /// The relay ID that shall be parsed.
    /// </param>
    /// <param name="runtimeType">
    /// The runtime type for which the ID shall be parsed.
    /// </param>
    /// <returns>
    /// Returns the parsed internal ID.
    /// </returns>
    NodeId Parse(string formattedId, Type runtimeType);
}
