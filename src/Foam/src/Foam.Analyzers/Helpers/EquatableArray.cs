using System.Collections;
using System.Collections.Immutable;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// An immutable sequence with structural equality for incremental pipeline values.
/// </summary>
internal readonly struct EquatableArray<TElement> : IReadOnlyList<TElement>, IEquatable<EquatableArray<TElement>>
    where TElement : IEquatable<TElement>
{
    private readonly ImmutableArray<TElement> _items;

    public EquatableArray(IEnumerable<TElement> items) => _items = items.ToImmutableArray();

    public int Count => _items.IsDefault ? 0 : _items.Length;

    public TElement this[int index] => _items[index];

    public bool Equals(EquatableArray<TElement> other)
    {
        if (_items == other._items)
        {
            return true;
        }
        if (Count != other.Count)
        {
            return false;
        }
        var comparer = EqualityComparer<TElement>.Default;
        for (var i = 0; i < Count; i++)
        {
            if (!comparer.Equals(this[i], other[i]))
            {
                return false;
            }
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<TElement> other && Equals(other);

    public override int GetHashCode()
    {
        var hash = 17;
        foreach (var item in this)
        {
            hash = unchecked(hash * 31 + (item?.GetHashCode() ?? 0));
        }
        return hash;
    }

    private ImmutableArray<TElement> Items => _items.IsDefault ? ImmutableArray<TElement>.Empty : _items;

    public ImmutableArray<TElement>.Enumerator GetEnumerator() => Items.GetEnumerator();

    IEnumerator<TElement> IEnumerable<TElement>.GetEnumerator() => ((IEnumerable<TElement>)Items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)Items).GetEnumerator();
}
