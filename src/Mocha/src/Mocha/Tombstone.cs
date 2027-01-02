namespace Mocha;

/// <summary>
/// Says that <see cref="Key"/> was deleted. It goes where <typeparamref name="TMessage"/> goes,
/// and a transport without tombstones refuses it.
/// </summary>
/// <param name="Key">The deleted key, which is also the partition key. It must not be null.</param>
public sealed record Tombstone<TMessage>(string Key) : ITombstone where TMessage : notnull
{
    /// <summary>
    /// Gets the deleted key.
    /// </summary>
    public string Key
    {
        get;
        init => field = value ?? throw ThrowHelper.TombstoneKeyRequired();
    } = Key ?? throw ThrowHelper.TombstoneKeyRequired();
}
