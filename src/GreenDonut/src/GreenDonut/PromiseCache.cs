using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GreenDonut;

/// <summary>
/// A memoization cache for <c>DataLoader</c>.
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
    private readonly Dictionary<Type, ImmutableArray<Subscription>> _subscriptions = [];
    private readonly List<IPromise> _promises = [];
    private readonly int _size;
    private readonly int _order;
    private List<object>? _replayBuffer;
    private int _usage;
    private volatile int _generation;
    private Entry? _head;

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
        var winner = Insert(candidate, null, out var subscriptions);
        if (winner == candidate)
        {
            candidate.Notify(subscriptions);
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
        if (Insert(candidate, source, out var subscriptions) != candidate)
        {
            return false;
        }

        interceptor?.TryAdd(key, promise);
        candidate.Notify(subscriptions);
        return true;
    }

    private Entry<T>? Insert<T>(
        Entry<T> candidate,
        Entry? source,
        out ImmutableArray<Subscription> subscriptions)
    {
        subscriptions = [];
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

            if (source is not null)
            {
                source.Lookups ??= new LookupSource(source.Key.Type, source.Source);
                candidate.Source = source.Lookups;
            }

            AppendEntryUnsafe(candidate);
            if (_usage > _size)
            {
                var last = _head!.Previous!;
                RemoveEntryUnsafe(last);
                _map.TryRemove(last.Key, out _);
                if (last.Source is { } origin)
                {
                    origin.Refresh = true;
                }
            }

            if (!candidate.Promise.IsClone && _subscriptions.Count > 0)
            {
                subscriptions = GetSubscriptionsUnsafe<T>();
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
                RemoveEntryUnsafe(entry);
                return true;
            }

            return false;
        }
    }

    /// <inheritdoc />
    public void Publish<T>(T value) => Publish(value, _generation);

    private void Publish<T>(T value, int generation)
    {
        if (value is null)
        {
            return;
        }

        var promise = Promise<T>.Create(value, cloned: true);
        ImmutableArray<Subscription> subscriptions;
        lock (_sync)
        {
            if (generation != _generation)
            {
                return;
            }

            _promises.Add(promise);
            subscriptions = GetSubscriptionsUnsafe<T>();
        }

        foreach (var subscription in subscriptions)
        {
            ((Subscription<T>)subscription).Publish(promise);
        }
    }

    /// <inheritdoc />
    public void PublishMany<T>(ReadOnlySpan<T> values) => PublishMany(values, _generation);

    private void PublishMany<T>(ReadOnlySpan<T> values, int generation)
    {
        var buffer = ArrayPool<Promise<T>>.Shared.Rent(values.Length);
        var count = 0;
        try
        {
            ImmutableArray<Subscription> subscriptions;
            lock (_sync)
            {
                if (generation != _generation)
                {
                    return;
                }

                foreach (var value in values)
                {
                    if (value is not null)
                    {
                        var promise = Promise<T>.Create(value, cloned: true);
                        buffer[count++] = promise;
                        _promises.Add(promise);
                    }
                }

                subscriptions = GetSubscriptionsUnsafe<T>();
            }

            foreach (var subscription in subscriptions)
            {
                var typed = (Subscription<T>)subscription;
                for (var i = 0; i < count; i++)
                {
                    typed.Publish(buffer[i]);
                }
            }
        }
        finally
        {
            buffer.AsSpan(0, count).Clear();
            ArrayPool<Promise<T>>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc />
    public IDisposable Subscribe<T>(
        Action<IPromiseCache, Promise<T>> next,
        string? skipCacheKeyType)
        => Subscribe(next, skipCacheKeyType, _generation);

    private IDisposable Subscribe<T>(
        Action<IPromiseCache, Promise<T>> next,
        string? skipCacheKeyType,
        int generation)
    {
        var subscription = new Subscription<T>(this, generation, next, skipCacheKeyType);
        List<object>? replay;
        lock (_sync)
        {
            if (generation != _generation)
            {
                return subscription;
            }

            replay = _replayBuffer;
            _replayBuffer = null;
            _subscriptions[typeof(T)] = GetSubscriptionsUnsafe<T>().Add(subscription);
            foreach (var promise in _promises)
            {
                if (promise is Promise<T>)
                {
                    (replay ??= []).Add(promise);
                }
            }

            // Insertion and subscription take their snapshots under the same lock.
            var current = _head;
            while (current is not null)
            {
                if (current is Entry<T> entry
                    && !entry.Promise.IsClone
                    && subscription.Accepts(entry.Key))
                {
                    (replay ??= []).Add(entry);
                }

                current = current.Next;
                if (current == _head)
                {
                    break;
                }
            }
        }

        if (replay is not null)
        {
            foreach (var item in replay)
            {
                if (item is Entry<T> entry)
                {
                    subscription.Replay(entry);
                }
                else
                {
                    subscription.Publish((Promise<T>)item);
                }
            }

            replay.Clear();
            lock (_sync)
            {
                _replayBuffer ??= replay;
            }
        }

        return subscription;
    }

    private ImmutableArray<Subscription> GetSubscriptionsUnsafe<T>()
        => _subscriptions.TryGetValue(typeof(T), out var subscriptions) ? subscriptions : [];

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
        if ((_order > _usage || _head == entry) && entry.Lookups is not { Refresh: true })
        {
            return;
        }

        ImmutableArray<Subscription> subscriptions;
        lock (_sync)
        {
            if (entry.Generation != _generation || entry.Next is null)
            {
                return;
            }

            if (_head != entry)
            {
                RemoveEntryUnsafe(entry);
                AppendEntryUnsafe(entry);
            }

            if (entry.Lookups is not { Refresh: true } lookups)
            {
                return;
            }

            lookups.Refresh = false;
            subscriptions = GetSubscriptionsUnsafe<T>();
        }

        foreach (var subscription in subscriptions)
        {
            var typed = (Subscription<T>)subscription;
            if (typed.IsLookup && typed.Accepts(entry.Key))
            {
                typed.Replay(entry);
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

    // Subscribers can write through this view only during the generation that notified them.
    private abstract class CacheView(PromiseCache owner, int generation) : IPromiseCache
    {
        protected PromiseCache Owner => owner;

        public int Generation => generation;

        protected bool IsCurrent => generation == owner._generation;

        public int Size => owner.Size;

        public int Usage => IsCurrent ? owner.Usage : 0;

        public Task<T> GetOrAddTask<T>(
            PromiseCacheKey key,
            Func<PromiseCacheKey, Promise<T>> createPromise)
            => owner.GetOrAddTask(key, createPromise, generation);

        public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise)
            => owner.TryAdd(key, promise, generation, this as Entry);

        public bool TryAdd<T>(PromiseCacheKey key, Func<Promise<T>> createPromise)
            => owner.TryAdd(key, createPromise, generation, this as Entry);

        public bool TryRemove(PromiseCacheKey key) => owner.TryRemove(key, generation);

        public void Publish<T>(T value) => owner.Publish(value, generation);

        public void PublishMany<T>(ReadOnlySpan<T> values) => owner.PublishMany(values, generation);

        public IDisposable Subscribe<T>(
            Action<IPromiseCache, Promise<T>> next,
            string? skipCacheKeyType)
            => owner.Subscribe(next, skipCacheKeyType, generation);

        public void Clear() => owner.Clear(generation);
    }

    // Alternate keys share this marker without retaining the original value after eviction.
    private sealed class LookupSource(string type, LookupSource? parent)
    {
        public readonly string Type = type;
        public readonly LookupSource? Parent = parent;
        public volatile bool Refresh;
    }

    private abstract class Entry(
        PromiseCache owner,
        int generation,
        PromiseCacheKey key) : CacheView(owner, generation)
    {
        public readonly PromiseCacheKey Key = key;
        public LookupSource? Source;
        public volatile LookupSource? Lookups;
        public Entry? Next;
        public Entry? Previous;

        public abstract void TryCancel();
    }

    private sealed class Entry<T>(
        PromiseCache owner,
        int generation,
        PromiseCacheKey key,
        Promise<T> promise) : Entry(owner, generation, key)
    {
        public readonly Promise<T> Promise = promise;

        public override void TryCancel() => Promise.TryCancel();

        public void Notify(ImmutableArray<Subscription> subscriptions)
        {
            if (subscriptions.IsEmpty)
            {
                return;
            }

            if (subscriptions.Length == 1)
            {
                var subscription = (Subscription<T>)subscriptions[0];
                if (subscription.Accepts(Key))
                {
                    subscription.Observe(this);
                }

                return;
            }

            Promise.Task.ContinueWith(
                static (task, state) =>
                {
                    var (entry, targets) = ((Entry<T>, ImmutableArray<Subscription>))state!;
                    foreach (var target in targets)
                    {
                        var typed = (Subscription<T>)target;
                        if (typed.Accepts(entry.Key))
                        {
                            typed.OnCompleted(task, entry);
                        }
                    }
                },
                (this, subscriptions),
                TaskContinuationOptions.OnlyOnRanToCompletion);
        }
    }

    private abstract class Subscription(PromiseCache owner, int generation)
        : CacheView(owner, generation), IDisposable
    {
        public abstract void Dispose();
    }

    private sealed class Subscription<T>(
        PromiseCache owner,
        int generation,
        Action<IPromiseCache, Promise<T>> next,
        string? skipCacheKeyType)
        : Subscription(owner, generation)
    {
        private volatile bool _disposed;
        private Action<Task<T>, object?>? _onCompleted;

        public bool IsLookup => next.Target is PromiseCacheObserver<T>;

        public bool Accepts(PromiseCacheKey key)
            => !string.Equals(skipCacheKeyType, key.Type, StringComparison.Ordinal);

        public void Publish(Promise<T> promise)
        {
            if (!_disposed && IsCurrent)
            {
                next(this, promise);
            }
        }

        public void Replay(Entry<T> entry)
        {
            var task = entry.Promise.Task;
            if (!task.IsCompleted)
            {
                Observe(entry);
            }
            else if (task.IsCompletedSuccessfully)
            {
                OnCompleted(task, entry);
            }
        }

        public void Observe(Entry<T> entry)
            => entry.Promise.Task.ContinueWith(
                _onCompleted ??= OnCompleted,
                entry,
                TaskContinuationOptions.OnlyOnRanToCompletion);

        public void OnCompleted(Task<T> task, object? state)
        {
            if (!_disposed && IsCurrent && task.Result is not null)
            {
                var entry = (Entry<T>)state!;
                next(entry, entry.Promise.Clone());
            }
        }

        public override void Dispose()
        {
            lock (Owner._sync)
            {
                if (!_disposed && IsCurrent)
                {
                    _disposed = true;
                    var subscriptions = Owner.GetSubscriptionsUnsafe<T>().Remove(this);
                    if (subscriptions.IsEmpty)
                    {
                        Owner._subscriptions.Remove(typeof(T));
                    }
                    else
                    {
                        Owner._subscriptions[typeof(T)] = subscriptions;
                    }
                }
            }
        }
    }
}
