using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GreenDonut;

/// <summary>
/// A memorization cache for <c>DataLoader</c>.
/// </summary>
public sealed class PromiseCache : IPromiseCache
{
    private const int MinimumSize = 10;
#if NET9_0_OR_GREATER
    private readonly Lock _sync = new();
#else
    private readonly object _sync = new();
#endif
    private readonly ConcurrentDictionary<PromiseCacheKey, Entry> _map = new();
    private readonly ConcurrentDictionary<Type, ImmutableArray<Subscription>> _subscriptions = new();
    private readonly List<IPromise> _promises = [];
    private readonly int _size;
    private readonly int _order;
    private List<(PromiseCacheKey? Key, IPromise Promise)>? _buffer;
    private int _usage;
    private int _generation;
    private Entry? _head;

    /// <summary>
    /// Creates a new instance of <see cref="PromiseCache"/>.
    /// </summary>
    /// <param name="size">
    /// The size of the cache. The minimum cache size is 10.
    /// </param>
    public PromiseCache(int size)
    {
        _size = size < MinimumSize ? MinimumSize : size;
        _order = Convert.ToInt32(size * 0.9);
    }

    /// <inheritdoc />
    public int Size => _size;

    /// <inheritdoc />
    public int Usage => _usage;

    public IPromiseCacheInterceptor? Interceptor { get; set; }

    /// <inheritdoc />
    public Task<T> GetOrAddTask<T>(PromiseCacheKey key, Func<PromiseCacheKey, Promise<T>> createPromise)
    {
        if (key.Type is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        ArgumentNullException.ThrowIfNull(createPromise);

        var interceptor = Interceptor;
        var generation = Volatile.Read(ref _generation);
        var read = true;

        var entry = _map.GetOrAdd(key, k =>
        {
            read = false;
            return interceptor is null
                ? AddNewEntry(k, createPromise(k))
                : new Entry(k, interceptor.GetOrAddPromise(k, createPromise));
        });

        var promise = (Promise<T>)entry.Value;

        if (read)
        {
            TouchEntryUnsafe(entry);
        }
        else if (!promise.IsClone)
        {
            promise.OnComplete(NotifySubscribers, new CacheAndKey(this, key, generation));
        }

        return promise.Task;
    }

    /// <inheritdoc />
    public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise)
    {
        if (key.Type is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        if (promise.Task is null)
        {
            throw new ArgumentNullException(nameof(promise));
        }

        var generation = Volatile.Read(ref _generation);
        var read = true;

        _map.GetOrAdd(key, k =>
        {
            read = false;
            return AddNewEntry(k, promise);
        });

        if (!read)
        {
            Interceptor?.TryAdd(key, promise);

            if (!promise.IsClone)
            {
                promise.OnComplete(NotifySubscribers, new CacheAndKey(this, key, generation));
            }
        }

        return !read;
    }

    /// <inheritdoc />
    public bool TryAdd<T>(PromiseCacheKey key, Func<Promise<T>> createPromise)
    {
        if (key.Type is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        ArgumentNullException.ThrowIfNull(createPromise);

        var generation = Volatile.Read(ref _generation);
        var read = true;

        var entry = _map.GetOrAdd(key, k =>
        {
            read = false;
            return AddNewEntry(k, createPromise());
        });

        if (!read)
        {
            var promise = (Promise<T>)entry.Value;

            Interceptor?.TryAdd(key, promise);

            if (!promise.IsClone)
            {
                promise.OnComplete(NotifySubscribers, new CacheAndKey(this, key, generation));
            }
        }

        return !read;
    }

    /// <inheritdoc />
    public bool TryRemove(PromiseCacheKey key)
    {
        if (_map.TryRemove(key, out var entry))
        {
            lock (_sync)
            {
                RemoveEntryUnsafe(entry);
            }

            return true;
        }

        return false;
    }

    /// <inheritdoc />
    public void Publish<T>(T value)
    {
        var promise = Promise<T>.Create(value, cloned: true);

        lock (_promises)
        {
            _promises.Add(promise);
        }

        if (_subscriptions.TryGetValue(typeof(T), out var subscriptions))
        {
            foreach (var subscription in subscriptions)
            {
                if (subscription is Subscription<T> casted)
                {
                    casted.OnNext(promise);
                }
            }
        }
    }

    /// <inheritdoc />
    public void PublishMany<T>(ReadOnlySpan<T> values)
    {
        var buffer = ArrayPool<Promise<T>>.Shared.Rent(values.Length);
        var bufferedPromises = buffer.AsSpan()[..values.Length];

        // first we add the promises tp the promise list, which we keep
        // for DataLoader that are not instantiated yet.
        // for this we need a quick lock as the list is shared.
        // once a DataLoader instantiate it can replay all promises that
        // were published before.
        lock (_promises)
        {
            for (var i = 0; i < values.Length; i++)
            {
                var promise = Promise<T>.Create(values[i], cloned: true);
                bufferedPromises[i] = promise;
                _promises.Add(promise);
            }
        }

        // now we notify all subscribers that are interested in the current promise type.
        if (_subscriptions.TryGetValue(typeof(T), out var subscriptions))
        {
            foreach (var subscription in subscriptions)
            {
                if (subscription is Subscription<T> casted)
                {
                    for (var i = 0; i < bufferedPromises.Length; i++)
                    {
                        casted.OnNext(bufferedPromises[i]);
                    }
                }
            }
        }

        // last we clear the buffer and return it to the pool.
        bufferedPromises.Clear();
        ArrayPool<Promise<T>>.Shared.Return(buffer);
    }

    /// <inheritdoc />
    public IDisposable Subscribe<T>(
        Action<IPromiseCache, Promise<T>> next,
        string? skipCacheKeyType)
    {
        var type = typeof(T);
        var promises = Interlocked.Exchange(ref _buffer, null) ?? [];
        var subscription = new Subscription<T>(this, next, skipCacheKeyType);

        _subscriptions.AddOrUpdate(
            type,
            _ => [subscription],
            (_, list) => list.Add(subscription));

        lock (_promises)
        {
            foreach (var promise in _promises)
            {
                if (promise is Promise<T>)
                {
                    promises.Add((null, promise));
                }
            }
        }

        lock (_sync)
        {
            var first = _head;
            var current = first;

            while (current is not null)
            {
                if (current.Value.Task.IsCompletedSuccessfully
                    && !current.Value.IsClone
                    && current.Value.Type == type)
                {
                    promises.Add((current.Key, current.Value.Clone()));
                }

                current = current.Next;

                if (current == first)
                {
                    break;
                }
            }
        }

        foreach (var entry in promises)
        {
            if (entry.Key.HasValue)
            {
                subscription.OnNext(entry.Key.Value, (Promise<T>)entry.Promise);
            }
            else
            {
                subscription.OnNext((Promise<T>)entry.Promise);
            }
        }

        promises.Clear();
        _buffer = Interlocked.CompareExchange(ref _buffer, promises, null);

        return subscription;
    }

    private void NotifySubscribers<T>(PromiseCacheKey key, Promise<T> promise, int generation)
    {
        if (!_subscriptions.ContainsKey(typeof(T)))
        {
            return;
        }

        // Clear() takes the same lock, so it cannot run while subscribers add entries.
        lock (_sync)
        {
            if (generation != _generation
                || !_subscriptions.TryGetValue(typeof(T), out var subscriptions))
            {
                return;
            }

            promise = promise.Clone();

            foreach (var subscription in subscriptions)
            {
                if (subscription is Subscription<T> casted)
                {
                    casted.OnNext(key, promise);
                }
            }
        }
    }

    private static void NotifySubscribers<T>(Promise<T> promise, CacheAndKey state)
        => state.Cache.NotifySubscribers(state.Key, promise, state.Generation);

    /// <inheritdoc />
    public void Clear()
    {
        lock (_sync)
        {
            _generation++;

            var current = _head;

            if (current is not null)
            {
                do
                {
                    current.Value.TryCancel();
                    current = current.Next;
                } while (current is not null && !ReferenceEquals(_head, current));
            }

            _map.Clear();
            _buffer?.Clear();
            _subscriptions.Clear();
            _promises.Clear();
            _head = null;
            _usage = 0;
        }
    }

    private Entry AddNewEntry(PromiseCacheKey key, IPromise promise)
    {
        lock (_sync)
        {
            var entry = new Entry(key, promise);
            AppendEntryUnsafe(entry);
            ClearSpaceForNewEntryUnsafe();
            return entry;
        }
    }

    private void ClearSpaceForNewEntryUnsafe()
    {
        while (_head is not null && _usage > _size)
        {
            var last = _head.Previous!;
            RemoveEntryUnsafe(last);
            _map.TryRemove(last.Key, out _);
        }
    }

    private void TouchEntryUnsafe(Entry touched)
    {
        if (_order > _usage || _head == touched)
        {
            return;
        }

        lock (_sync)
        {
            if (RemoveEntryUnsafe(touched))
            {
                AppendEntryUnsafe(touched);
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

    private bool RemoveEntryUnsafe(Entry entry)
    {
        if (entry.Next == null)
        {
            return false;
        }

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

            entry.Next = null;
            entry.Previous = null;
        }

        _usage--;
        return true;
    }

    private sealed class Entry(PromiseCacheKey key, IPromise value)
    {
        public readonly PromiseCacheKey Key = key;
        public readonly IPromise Value = value;
        public Entry? Next;
        public Entry? Previous;
    }

    private sealed class Subscription<T>(
        PromiseCache owner,
        Action<IPromiseCache, Promise<T>> next,
        string? skipCacheKeyType)
        : Subscription(typeof(T), owner._subscriptions)
    {
        public void OnNext(PromiseCacheKey key, Promise<T> promise)
        {
            if (promise.Task.IsCompletedSuccessfully
                && promise.Task.Result is not null
                && skipCacheKeyType?.Equals(key.Type, StringComparison.Ordinal) != true)
            {
                next(owner, promise);
            }
        }

        public void OnNext(Promise<T> promise)
        {
            if (promise.Task.IsCompletedSuccessfully
                && promise.Task.Result is not null)
            {
                next(owner, promise);
            }
        }
    }

    private abstract class Subscription(
        Type type,
        ConcurrentDictionary<Type, ImmutableArray<Subscription>> subscriptions)
        : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                subscriptions.AddOrUpdate(
                    type,
                    _ => [this],
                    (_, list) => list.Remove(this));

                _disposed = true;
            }
        }
    }

    private readonly struct CacheAndKey(PromiseCache cache, PromiseCacheKey key, int generation)
    {
        public PromiseCache Cache { get; } = cache;

        public PromiseCacheKey Key { get; } = key;

        public int Generation { get; } = generation;
    }
}
