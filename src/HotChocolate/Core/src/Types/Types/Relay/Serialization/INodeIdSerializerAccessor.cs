namespace HotChocolate.Types.Relay;

/// <summary>
/// The node ID serializer accessor provides access to the node ID serializer.
/// </summary>
public interface INodeIdSerializerAccessor
{
    /// <summary>
    /// Gets the node ID serializer.
    /// </summary>
    INodeIdSerializer Serializer { get; }
}
