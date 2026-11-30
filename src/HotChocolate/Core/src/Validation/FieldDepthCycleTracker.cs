using HotChocolate.Language;

namespace HotChocolate.Validation;

/// <summary>
/// Allows to track field cycle depths in a GraphQL query.
/// </summary>
public sealed class FieldDepthCycleTracker
{
    private const int MaxPooledCounts = 16;

    private readonly Dictionary<SchemaCoordinate, CoordinateLimit> _coordinates = new();
    private readonly Stack<Dictionary<SchemaCoordinate, int>> _countsPool = [];
    private readonly List<(SchemaCoordinate Coordinate, int Added)> _fragmentEntries = [];
    private readonly Dictionary<string, (int Start, int Length)> _fragmentRanges =
        new(StringComparer.Ordinal);
    private readonly List<CoordinateLimit> _limits = new();
    private readonly Stack<FragmentMeasure> _measuring = [];
    private ushort? _defaultMaxAllowed;

    /// <summary>
    /// Adds a field coordinate to the tracker.
    /// </summary>
    /// <param name="coordinate">
    /// A field coordinate.
    /// </param>
    /// <returns>
    /// <c>true</c> if the field coordinate has not reached its cycle depth limit;
    /// otherwise, <c>false</c>.
    /// </returns>
    public bool Add(SchemaCoordinate coordinate)
    {
        if (!_coordinates.TryGetValue(coordinate, out var limit))
        {
            if (!_defaultMaxAllowed.HasValue)
            {
                return true;
            }

            _limits.TryPop(out limit);
            limit ??= new CoordinateLimit();
            limit.Reset(_defaultMaxAllowed.Value);
            _coordinates.Add(coordinate, limit);
        }

        var count = limit.Count;

        if (!limit.Add())
        {
            return false;
        }

        Measure(coordinate, count, limit.Count);

        return true;
    }

    /// <summary>
    /// Checks the field coordinates that a measured fragment adds against their cycle depth
    /// limits at the current counts, without changing the counts.
    /// Within a fragment that is being measured, a fragment that passes counts toward its measure.
    /// </summary>
    /// <param name="fragmentName">
    /// The name of a fragment that was measured.
    /// </param>
    /// <returns>
    /// <c>true</c> if no field coordinate exceeds its cycle depth limit with the fragment added;
    /// otherwise, <c>false</c>.
    /// </returns>
    internal bool AddFragment(string fragmentName)
    {
        var (start, length) = _fragmentRanges[fragmentName];
        var end = start + length;

        for (var i = start; i < end; i++)
        {
            var (coordinate, added) = _fragmentEntries[i];
            var limit = _coordinates[coordinate];

            if (limit.Count + added > limit.MaxAllowed)
            {
                return false;
            }
        }

        if (_measuring.Count > 0)
        {
            for (var i = start; i < end; i++)
            {
                var (coordinate, added) = _fragmentEntries[i];
                var count = _coordinates[coordinate].Count;
                Measure(coordinate, count, count + added);
            }
        }

        return true;
    }

    /// <summary>
    /// Starts measuring the field coordinates that a fragment adds.
    /// </summary>
    internal void BeginFragment()
        => _measuring.Push(new FragmentMeasure(RentCounts(), RentCounts()));

    /// <summary>
    /// Completes the measure started by the last call to <see cref="BeginFragment"/>
    /// and stores it for the fragment.
    /// </summary>
    /// <param name="fragmentName">
    /// The name of the measured fragment.
    /// </param>
    internal void EndFragment(string fragmentName)
    {
        var measure = _measuring.Pop();
        var start = _fragmentEntries.Count;

        foreach (var entry in measure.Added)
        {
            _fragmentEntries.Add((entry.Key, entry.Value));
        }

        _fragmentRanges.Add(fragmentName, (start, _fragmentEntries.Count - start));
        ReturnCounts(measure.StartCounts);
        ReturnCounts(measure.Added);
    }

    /// <summary>
    /// Specifies whether a fragment was measured.
    /// </summary>
    /// <param name="fragmentName">
    /// The name of a fragment.
    /// </param>
    /// <returns>
    /// <c>true</c> if the fragment was measured; otherwise, <c>false</c>.
    /// </returns>
    internal bool IsFragmentMeasured(string fragmentName)
        => _fragmentRanges.ContainsKey(fragmentName);

    /// <summary>
    /// Removes a field coordinate from the tracker.
    /// </summary>
    /// <param name="coordinate">
    /// A field coordinate.
    /// </param>
    public void Remove(SchemaCoordinate coordinate)
    {
        if (_coordinates.TryGetValue(coordinate, out var limit))
        {
            limit.Remove();
        }
    }

    /// <summary>
    /// Initializes the field depth tracker with the specified limits.
    /// </summary>
    /// <param name="limits">
    /// A collection of field coordinates and their cycle depth limits.
    /// </param>
    /// <param name="defaultMaxAllowed">
    /// The default cycle depth limit for coordinates that were not explicitly defined.
    /// </param>
    public void Initialize(
        IEnumerable<(SchemaCoordinate Coordinate, ushort MaxAllowed)> limits,
        ushort? defaultMaxAllowed = null)
    {
        ClearFragments();

        foreach (var (coordinate, maxAllowed) in limits)
        {
            _limits.TryPop(out var limit);
            limit ??= new CoordinateLimit();
            limit.Reset(maxAllowed);
            _coordinates.Add(coordinate, limit);
        }

        _defaultMaxAllowed = defaultMaxAllowed;
    }

    /// <summary>
    /// Resets the field depth tracker.
    /// </summary>
    public void Reset()
    {
        _limits.AddRange(_coordinates.Values);
        _coordinates.Clear();
        ClearFragments();
    }

    private void ClearFragments()
    {
        _fragmentEntries.Clear();
        _fragmentRanges.Clear();

        while (_measuring.Count > 0)
        {
            var measure = _measuring.Pop();
            ReturnCounts(measure.Added);
            ReturnCounts(measure.StartCounts);
        }
    }

    /// <summary>
    /// Records in the innermost fragment being measured how far a field coordinate's count rose
    /// above its count at the fragment's spread, keeping the highest value; does nothing when no
    /// fragment is being measured.
    /// </summary>
    /// <param name="coordinate">
    /// A field coordinate.
    /// </param>
    /// <param name="countBefore">
    /// The count of the field coordinate before it was added.
    /// </param>
    /// <param name="countAfter">
    /// The count of the field coordinate after it was added.
    /// </param>
    private void Measure(SchemaCoordinate coordinate, int countBefore, int countAfter)
    {
        if (_measuring.Count == 0)
        {
            return;
        }

        var measure = _measuring.Peek();

        if (!measure.StartCounts.TryGetValue(coordinate, out var startCount))
        {
            startCount = countBefore;
            measure.StartCounts.Add(coordinate, startCount);
        }

        var added = countAfter - startCount;

        if (!measure.Added.TryGetValue(coordinate, out var maxAdded) || added > maxAdded)
        {
            measure.Added[coordinate] = added;
        }
    }

    private Dictionary<SchemaCoordinate, int> RentCounts()
        => _countsPool.Count > 0 ? _countsPool.Pop() : [];

    private void ReturnCounts(Dictionary<SchemaCoordinate, int> counts)
    {
        if (_countsPool.Count < MaxPooledCounts)
        {
            counts.Clear();
            _countsPool.Push(counts);
        }
    }

    /// <summary>
    /// The measure of a fragment that is being walked.
    /// </summary>
    /// <param name="startCounts">
    /// The count of each field coordinate at the fragment's spread.
    /// </param>
    /// <param name="added">
    /// The highest amount by which each field coordinate's count rose above its count at the
    /// fragment's spread.
    /// </param>
    private readonly struct FragmentMeasure(
        Dictionary<SchemaCoordinate, int> startCounts,
        Dictionary<SchemaCoordinate, int> added)
    {
        public Dictionary<SchemaCoordinate, int> Added { get; } = added;

        public Dictionary<SchemaCoordinate, int> StartCounts { get; } = startCounts;
    }
}
