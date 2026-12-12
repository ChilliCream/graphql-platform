using System.Runtime.CompilerServices;

namespace HotChocolate.Execution;

/// <summary>
/// Represents the condition flags evaluated for a request.
/// </summary>
public readonly struct ConditionFlags
{
    /// <summary>
    /// Initializes a new instance of <see cref="ConditionFlags"/>.
    /// </summary>
    /// <param name="word0">The flags for condition indexes 0 through 63.</param>
    /// <param name="overflow">The flags for condition indexes 64 and above.</param>
    public ConditionFlags(ulong word0, ulong[]? overflow = null)
    {
        Word0 = word0;
        Overflow = overflow;
    }

    /// <summary>
    /// Gets the flags for condition indexes 0 through 63.
    /// </summary>
    public ulong Word0
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get;
    }

    /// <summary>
    /// Gets the flags for condition indexes 64 and above.
    /// </summary>
    public ulong[]? Overflow
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get;
    }

    /// <summary>
    /// Gets whether the flag at the specified condition index is set.
    /// A condition index beyond the stored overflow words is not set.
    /// </summary>
    /// <param name="index">The condition index.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSet(int index)
        => (uint)index < 64u
            ? (Word0 & (1ul << index)) != 0
            : IsOverflowSet(index);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool IsOverflowSet(int index)
    {
        var overflow = Overflow;
        var word = (index >> 6) - 1;

        return overflow is not null
            && (uint)word < (uint)overflow.Length
            && (overflow[word] & (1ul << (index & 63))) != 0;
    }
}
