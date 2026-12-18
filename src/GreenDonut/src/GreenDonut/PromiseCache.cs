using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GreenDonut;

/// <summary>
/// A memoization cache for <c>DataLoader</c>.
/// </summary>
public sealed partial class PromiseCache : IPromiseCache
{
    private const int MinimumSize = 10;
#if NET9_0_OR_GREATER
    private readonly Lock _sync = new();
#else
    private readonly object _sync = new();
#endif
    private readonly ConcurrentDictionary<PromiseCacheKey, Entry> _map =
        new(concurrencyLevel: 1, capacity: 31);
    private readonly Dictionary<Type, ImmutableArray<Subscription>> _subscriptions = [];
    private readonly List<IPromise> _promises = [];
    private readonly int _size;
    private readonly int _order;
    private List<(object Item, ReplayAction Action)>? _replayBuffer;
    private int _usage;
    private volatile int _generation;
    private Entry? _head;
    private List<Entry>? _intercepted;
    private volatile int _removals;

    /// <summary>
    /// Creates a new instance of <see cref="PromiseCache"/>.
    /// </summary>
    /// <param name="size">
    /// The size of the cache. The minimum cache size is 10.
    /// </param>
    public PromiseCache(int size)
    {
        _size = Math.Max(size, MinimumSize);
        _order = Convert.ToInt32(size * 0.9);
    }

    /// <inheritdoc />
    public int Size => _size;

    /// <inheritdoc />
    public int Usage => _usage;

    public IPromiseCacheInterceptor? Interceptor { get; set; }

    /// <inheritdoc />
    public Task<T> GetOrAddTask<T>(
        PromiseCacheKey key,
        Func<PromiseCacheKey, Promise<T>> createPromise)
        => GetOrAddTask(key, createPromise, _generation);

    private Task<T> GetOrAddTask<T>(
        PromiseCacheKey key,
        Func<PromiseCacheKey, Promise<T>> createPromise,
        int generation)
    {
        ArgumentNullException.ThrowIfNull(key.Type, nameof(key));
        ArgumentNullException.ThrowIfNull(createPromise);

        if (_map.TryGetValue(key, out var cached) && cached.Generation == generation)
        {
            var entry = (Entry<T>)cached;
            TouchEntry(entry);
            return entry.Promise.Task;
        }

        var interceptor = Interceptor;
        if (generation != _generation)
        {
            return createPromise(key).Task;
        }

        var promise = interceptor is null
            ? createPromise(key)
            : interceptor.GetOrAddPromise(key, createPromise);
        var candidate = new Entry<T>(this, generation, key, promise);
        var winner = Insert(candidate, interceptor is not null, out var observe);
        if (observe)
        {
            candidate.Observe();
        }

        return winner?.Promise.Task ?? promise.Task;
    }

    /// <inheritdoc />
    public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise)
        => TryAdd(key, promise, _generation, null);

    private bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise, int generation, Entry? source)
    {
        ArgumentNullException.ThrowIfNull(key.Type, nameof(key));
        ArgumentNullException.ThrowIfNull(promise.Task, nameof(promise));

        if (generation != _generation || _map.ContainsKey(key))
        {
            return false;
        }

        return TryInsert(key, promise, generation, source);
    }

    /// <inheritdoc />
    public bool TryAdd<T>(PromiseCacheKey key, Func<Promise<T>> createPromise)
        => TryAdd(key, createPromise, _generation, null);

    private bool TryAdd<T>(
        PromiseCacheKey key,
        Func<Promise<T>> createPromise,
        int generation,
        Entry? source)
    {
        ArgumentNullException.ThrowIfNull(key.Type, nameof(key));
        ArgumentNullException.ThrowIfNull(createPromise);

        if (generation != _generation || _map.ContainsKey(key))
        {
            return false;
        }

        return TryInsert(key, createPromise(), generation, source);
    }

    private bool TryInsert<T>(
        PromiseCacheKey key,
        Promise<T> promise,
        int generation,
        Entry? source)
    {
        var interceptor = Interceptor;
        if (!promise.IsClone && source is not null)
        {
            // A chain of transformed lookups stops when it returns to a previous loader.
            for (var current = source.Source; current is not null; current = current.Parent)
            {
                if (current.Type == key.Type)
                {
                    promise = promise.Clone();
                    break;
                }
            }
        }

        var candidate = new Entry<T>(this, generation, key, promise);
        if (source is not null && !promise.IsClone)
        {
            candidate.Source = new LookupSource(source.Key.Type, source.Source);
        }

        if (Insert(candidate, false, out var observe) != candidate)
        {
            return false;
        }

        interceptor?.TryAdd(key, promise);
        if (observe)
        {
            candidate.Observe();
        }

        return true;
    }

    private Entry<T>? Insert<T>(
        Entry<T> candidate,
        bool intercepted,
        out bool observe)
    {
        observe = false;
        lock (_sync)
        {
            if (candidate.Generation != _generation)
            {
                return null;
            }

            var winner = _map.GetOrAdd(candidate.Key, candidate);
            if (winner != candidate)
            {
                return (Entry<T>)winner;
            }

            if (intercepted)
            {
                (_intercepted ??= []).Add(candidate);
            }
            else
            {
                AppendEntryUnsafe(candidate);
                if (_usage > _size)
                {
                    var last = _head!.Previous!;
                    RemoveEntryUnsafe(last);
                    _map.TryRemove(last.Key, out _);
                    _removals++;
                }
            }

            if (!candidate.Promise.IsClone && _subscriptions.Count > 0)
            {
                observe = candidate.Capture(GetSubscriptionsUnsafe<T>());
            }

            return candidate;
        }
    }

    /// <inheritdoc />
    public bool TryRemove(PromiseCacheKey key) => TryRemove(key, _generation);

    private bool TryRemove(PromiseCacheKey key, int generation)
    {
        lock (_sync)
        {
            if (generation == _generation && _map.TryRemove(key, out var entry))
            {
                if (entry.Next is null)
                {
                    _intercepted!.Remove(entry);
                }
                else
                {
                    RemoveEntryUnsafe(entry);
                }

                _removals++;
                return true;
            }

            return false;
        }
    }

    /// <inheritdoc />
    public void Clear() => Clear(_generation);

    private void Clear(int generation)
    {
        Entry? entry;
        lock (_sync)
        {
            if (generation != _generation)
            {
                return;
            }

            _map.Clear();
            _subscriptions.Clear();
            _promises.Clear();
            _intercepted?.Clear();
            entry = _head;
            _head = null;
            _usage = 0;
            _generation++;
        }

        var first = entry;
        while (entry is not null)
        {
            var next = entry.Next;
            entry.Next = null;
            entry.Previous = null;
            entry.TryCancel();
            entry = next == first ? null : next;
        }
    }

    private void TouchEntry<T>(Entry<T> entry)
    {
        if ((_order > _usage || _head == entry)
            && (entry.Lookups is null || entry.CheckedAt == _removals))
        {
            return;
        }

        Lookup<T>? lookups;
        lock (_sync)
        {
            if (entry.Generation != _generation)
            {
                return;
            }

            if (_head != entry && entry.Next is not null)
            {
                RemoveEntryUnsafe(entry);
                AppendEntryUnsafe(entry);
            }

            if (entry.Lookups is null || entry.CheckedAt == _removals)
            {
                return;
            }

            entry.CheckedAt = _removals;
            lookups = entry.Lookups;
        }

        for (var lookup = lookups; lookup is not null; lookup = lookup.Next)
        {
            if (!_map.ContainsKey(lookup.Key))
            {
                lookup.View.Refresh();
            }
        }
    }

    private void AppendEntryUnsafe(Entry newEntry)
    {
        if (_head is not null)
        {
            newEntry.Next = _head;
            newEntry.Previous = _head.Previous;
            _head.Previous!.Next = newEntry;
            _head.Previous = newEntry;
            _head = newEntry;
        }
        else
        {
            newEntry.Next = newEntry;
            newEntry.Previous = newEntry;
            _head = newEntry;
        }

        _usage++;
    }

    private void RemoveEntryUnsafe(Entry entry)
    {
        if (entry.Next == entry)
        {
            _head = null;
        }
        else
        {
            entry.Next!.Previous = entry.Previous;
            entry.Previous!.Next = entry.Next;
            if (_head == entry)
            {
                _head = entry.Next;
            }
        }

        entry.Next = null;
        entry.Previous = null;
        _usage--;
    }
}
