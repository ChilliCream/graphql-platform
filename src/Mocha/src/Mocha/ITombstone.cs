namespace Mocha;

/// <summary>
/// A <see cref="Tombstone{TMessage}"/> of any message type.
/// </summary>
internal interface ITombstone
{
    string Key { get; }
}
