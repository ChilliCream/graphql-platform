using System.Buffers;

namespace Mocha.Transport.Kafka;

/// <summary>
/// The rules of Kafka for topic names.
/// </summary>
internal static class KafkaTopicName
{
    private const int MaxLength = 249;

    private static readonly SearchValues<char> s_characters =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-");

    /// <summary>
    /// Throws when Kafka does not allow the name.
    /// </summary>
    /// <exception cref="InvalidOperationException">Kafka does not allow the name.</exception>
    public static void EnsureValid(string? name)
    {
        if (name is null or "." or ".."
            || name.Length is 0 or > MaxLength
            || name.AsSpan().ContainsAnyExcept(s_characters))
        {
            throw ThrowHelper.InvalidTopicName(name);
        }
    }
}
