using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace HotChocolate.Execution.Processing;

/// <summary>
/// Holds the defer usages and the interned defer usage sets of one operation.
/// Writes happen only while the operation is compiled, under the compile lock of the operation.
/// </summary>
internal sealed class DeferUsageRegistry
{
    private Dictionary<DeferUsageKey, DeferUsage>? _usages;
    private Dictionary<DeferUsageSet, DeferUsageSet>? _setLookup;
    private DeferUsageSet?[] _singleSets = [];
    private DeferUsageSet[] _sets = [];

    /// <summary>
    /// Gets a snapshot of the interned defer usage sets, ordered by <see cref="DeferUsageSet.Index"/>.
    /// </summary>
    public ImmutableArray<DeferUsageSet> Sets
        => ImmutableCollectionsMarshal.AsImmutableArray(Volatile.Read(ref _sets));

    /// <summary>
    /// Gets the defer usage for the specified values, creating it with the next ordinal if it does not exist.
    /// </summary>
    public DeferUsage GetOrCreateUsage(string? label, DeferUsage? parent, int deferConditionIndex)
    {
        var usages = _usages ??= [];
        var key = new DeferUsageKey(label, parent, deferConditionIndex);

        if (!usages.TryGetValue(key, out var usage))
        {
            usage = new DeferUsage(label, parent, deferConditionIndex) { Ordinal = usages.Count };
            usages.Add(key, usage);
        }

        return usage;
    }

    /// <summary>
    /// Gets the interned defer usage set of the distinct <paramref name="usages"/>, which may be in any order.
    /// </summary>
    public DeferUsageSet Intern(ReadOnlySpan<DeferUsage> usages)
    {
        if (usages.Length == 1)
        {
            return InternSingle(usages[0]);
        }

        return InternMulti(usages);
    }

    private DeferUsageSet InternSingle(DeferUsage usage)
    {
        var ordinal = usage.Ordinal;

        if ((uint)ordinal < (uint)_singleSets.Length && _singleSets[ordinal] is { } existing)
        {
            if (ReferenceEquals(existing.Usages[0], usage))
            {
                return existing;
            }

            return InternMulti([usage]);
        }

        if ((uint)ordinal < 4096u)
        {
            if (ordinal >= _singleSets.Length)
            {
                var newLength = Math.Max(
                    ordinal + 1,
                    _singleSets.Length == 0 ? 4 : _singleSets.Length * 2);
                Array.Resize(ref _singleSets, newLength);
            }

            var set = AddSet([usage]);
            _singleSets[ordinal] = set;
            return set;
        }

        return InternMulti([usage]);
    }

    private DeferUsageSet InternMulti(ReadOnlySpan<DeferUsage> usages)
    {
        if (IsSortedByOrdinal(usages))
        {
            return InternSorted(usages);
        }

        var rented = ArrayPool<DeferUsage>.Shared.Rent(usages.Length);
        var sorted = rented.AsSpan(0, usages.Length);
        usages.CopyTo(sorted);
        sorted.Sort(static (x, y) => x.Ordinal.CompareTo(y.Ordinal));

        try
        {
            return InternSorted(sorted);
        }
        finally
        {
            sorted.Clear();
            ArrayPool<DeferUsage>.Shared.Return(rented);
        }
    }

    private DeferUsageSet InternSorted(ReadOnlySpan<DeferUsage> sorted)
    {
#if NET9_0_OR_GREATER
        if (_setLookup is not null
            && _setLookup.GetAlternateLookup<ReadOnlySpan<DeferUsage>>().TryGetValue(sorted, out var existing))
        {
            return existing;
        }

        var set = AddSet(sorted.ToArray());
        (_setLookup ??= new(DeferUsageSetComparer.Instance)).Add(set, set);
        return set;
#else
        var candidate = new DeferUsageSet(sorted.ToArray(), _sets.Length);

        if (_setLookup is not null && _setLookup.TryGetValue(candidate, out var existing))
        {
            return existing;
        }

        (_setLookup ??= []).Add(candidate, candidate);
        PublishSet(candidate);
        return candidate;
#endif
    }

    private DeferUsageSet AddSet(DeferUsage[] usages)
    {
        var set = new DeferUsageSet(usages, _sets.Length);
        PublishSet(set);
        return set;
    }

    private void PublishSet(DeferUsageSet set)
    {
        var sets = new DeferUsageSet[_sets.Length + 1];
        _sets.AsSpan().CopyTo(sets);
        sets[^1] = set;
        Volatile.Write(ref _sets, sets);
    }

    private static bool IsSortedByOrdinal(ReadOnlySpan<DeferUsage> usages)
    {
        for (var i = 1; i < usages.Length; i++)
        {
            if (usages[i - 1].Ordinal > usages[i].Ordinal)
            {
                return false;
            }
        }

        return true;
    }

    private readonly struct DeferUsageKey(string? label, DeferUsage? parent, int deferConditionIndex)
        : IEquatable<DeferUsageKey>
    {
        public string? Label { get; } = label;

        public DeferUsage? Parent { get; } = parent;

        public int DeferConditionIndex { get; } = deferConditionIndex;

        public bool Equals(DeferUsageKey other)
            => DeferConditionIndex == other.DeferConditionIndex
                && ReferenceEquals(Parent, other.Parent)
                && string.Equals(Label, other.Label, StringComparison.Ordinal);

        public override bool Equals(object? obj)
            => obj is DeferUsageKey other && Equals(other);

        public override int GetHashCode()
            => HashCode.Combine(
                Label is null ? 0 : StringComparer.Ordinal.GetHashCode(Label),
                Parent is null ? 0 : RuntimeHelpers.GetHashCode(Parent),
                DeferConditionIndex);
    }

#if NET9_0_OR_GREATER
    private sealed class DeferUsageSetComparer
        : IEqualityComparer<DeferUsageSet>
        , IAlternateEqualityComparer<ReadOnlySpan<DeferUsage>, DeferUsageSet>
    {
        public static readonly DeferUsageSetComparer Instance = new();

        public bool Equals(DeferUsageSet? x, DeferUsageSet? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            return x is not null
                && y is not null
                && x.Equals(y);
        }

        public int GetHashCode(DeferUsageSet obj)
            => obj.GetHashCode();

        public bool Equals(ReadOnlySpan<DeferUsage> alternate, DeferUsageSet other)
            => DeferUsageSet.SequenceReferenceEqual(alternate, other.Usages);

        public int GetHashCode(ReadOnlySpan<DeferUsage> alternate)
            => DeferUsageSet.ComputeHashCode(alternate);

        public DeferUsageSet Create(ReadOnlySpan<DeferUsage> alternate)
            => throw new NotSupportedException();
    }
#endif
}
