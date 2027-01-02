using System.Buffers;
using System.Diagnostics.CodeAnalysis;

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
    /// Whether Kafka allows the name.
    /// </summary>
    public static bool IsValid([NotNullWhen(true)] string? name)
        => name is not (null or "." or "..")
            && name.Length is > 0 and <= MaxLength
            && !name.AsSpan().ContainsAnyExcept(s_characters);

    /// <summary>
    /// Throws when Kafka does not allow the name.
    /// </summary>
    /// <exception cref="InvalidOperationException">Kafka does not allow the name.</exception>
    public static void EnsureValid(string? name)
    {
        if (!IsValid(name))
        {
            throw ThrowHelper.InvalidTopicName(name);
        }
    }
}
