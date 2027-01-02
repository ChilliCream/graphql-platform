using System.Buffers;
using System.Text;

namespace Mocha;

/// <summary>
/// Reads a <see cref="Tombstone{TMessage}"/> from a body that holds its key in UTF-8. A tombstone
/// has no content, so writing one writes nothing. In AOT mode without the source generator, add it
/// to the tombstone type of every tombstone that a handler takes.
/// </summary>
public sealed class TombstoneSerializer<TMessage> : IMessageSerializer where TMessage : notnull
{
    // A key with replaced characters could delete the wrong thing.
    private static readonly UTF8Encoding s_strictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <inheritdoc />
    public MessageContentType ContentType => MessageContentType.Tombstone;

    /// <inheritdoc />
    public object? Deserialize(ReadOnlyMemory<byte> body)
        => new Tombstone<TMessage>(s_strictUtf8.GetString(body.Span));

    /// <inheritdoc />
    public T? Deserialize<T>(ReadOnlyMemory<byte> body)
        => Deserialize(body) is T result ? result : default;

    /// <inheritdoc />
    public void Serialize<T>(T message, IBufferWriter<byte> writer)
    {
    }

    /// <inheritdoc />
    public void Serialize(object message, IBufferWriter<byte> writer)
    {
    }
}
