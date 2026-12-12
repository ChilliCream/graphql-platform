using System.Runtime.CompilerServices;

namespace HotChocolate.Execution.Processing;

/// <summary>
/// Represents the distinct defer usages that contain a selection, without the usages whose
/// parent chain includes another usage of the set.
/// </summary>
internal sealed class DeferUsageSet : IEquatable<DeferUsageSet>
{
    private readonly int _hashCode;

    /// <summary>
    /// Initializes a new instance of <see cref="DeferUsageSet"/>.
    /// </summary>
    /// <param name="usages">The distinct defer usages of the set, sorted by <see cref="DeferUsage.Ordinal"/>.</param>
    /// <param name="index">The index of this set in the defer usage sets of its operation.</param>
    public DeferUsageSet(DeferUsage[] usages, int index)
    {
        ArgumentNullException.ThrowIfNull(usages);

        Usages = usages;
        Index = index;

        var word0 = 0ul;
        var maxIndex = -1;
        var hashCode = new HashCode();

        for (var i = 0; i < usages.Length; i++)
        {
            var usage = usages[i];
            hashCode.Add(RuntimeHelpers.GetHashCode(usage));

            for (var chain = usage; chain is not null; chain = chain.Parent)
            {
                var conditionIndex = chain.DeferConditionIndex;

                if ((uint)conditionIndex < 64u)
                {
                    word0 |= 1ul << conditionIndex;
                }
                else if (conditionIndex > maxIndex)
                {
                    maxIndex = conditionIndex;
                }
            }
        }

        _hashCode = hashCode.ToHashCode();
        DeferMask = word0;
        WideDeferMask = maxIndex >= 64 ? BuildWideDeferMask(usages, maxIndex) : null;
    }

    /// <summary>
    /// Gets the defer usages of this set, sorted by <see cref="DeferUsage.Ordinal"/>.
    /// </summary>
    public DeferUsage[] Usages { get; }

    /// <summary>
    /// Gets the index of this set in the defer usage sets of its operation.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// Gets the bitmask of condition indexes 0 through 63 across every usage in this set and its parents.
    /// </summary>
    internal ulong DeferMask { get; }

    /// <summary>
    /// Gets the overflow bitmask words for condition indexes 64 and above, or <c>null</c> when narrow.
    /// </summary>
    internal ulong[]? WideDeferMask { get; }

    /// <inheritdoc />
    public bool Equals(DeferUsageSet? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return other is not null
            && other._hashCode == _hashCode
            && SequenceReferenceEqual(Usages, other.Usages);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is DeferUsageSet other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => _hashCode;

    internal static int ComputeHashCode(ReadOnlySpan<DeferUsage> usages)
    {
        var hashCode = new HashCode();

        for (var i = 0; i < usages.Length; i++)
        {
            hashCode.Add(RuntimeHelpers.GetHashCode(usages[i]));
        }

        return hashCode.ToHashCode();
    }

    internal static bool SequenceReferenceEqual(
        ReadOnlySpan<DeferUsage> left,
        ReadOnlySpan<DeferUsage> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            if (!ReferenceEquals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong[] BuildWideDeferMask(DeferUsage[] usages, int maxIndex)
    {
        var overflow = new ulong[maxIndex >> 6];

        for (var i = 0; i < usages.Length; i++)
        {
            for (var chain = usages[i]; chain is not null; chain = chain.Parent)
            {
                var conditionIndex = chain.DeferConditionIndex;

                if (conditionIndex >= 64)
                {
                    overflow[(conditionIndex >> 6) - 1] |= 1ul << (conditionIndex & 63);
                }
            }
        }

        return overflow;
    }
}
