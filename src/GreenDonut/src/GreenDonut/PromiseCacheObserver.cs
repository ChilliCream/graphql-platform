namespace GreenDonut;

/// <summary>
/// Provides factory methods to create <see cref="IPromiseCacheObserver"/>s.
/// </summary>
public static class PromiseCacheObserver
{
    /// <summary>
    /// Creates a <see cref="IPromiseCacheObserver"/> that creates lookups.
    /// </summary>
    /// <param name="createLookup">
    /// A delegate to create a lookup key from the cached value.
    /// </param>
    /// <param name="dataLoader">
    /// The data loader that observes the cache.
    /// </param>
    /// <typeparam name="TKey">
    /// The type of the lookup key.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The type of the cached value.
    /// </typeparam>
    /// <returns>
    /// Returns a new instance of <see cref="IPromiseCacheObserver"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Throws if <paramref name="createLookup"/> is <c>null</c> or
    /// if <paramref name="dataLoader"/> is <c>null</c>.
    /// </exception>
    public static IPromiseCacheObserver Create<TKey, TValue>(
        Func<TValue, TKey> createLookup,
        DataLoaderBase<TKey, TValue> dataLoader)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(createLookup);
        ArgumentNullException.ThrowIfNull(dataLoader);

        return new PromiseCacheObserver<TKey, TValue>(createLookup, dataLoader.CacheKeyType);
    }

    /// <summary>
    /// Creates a <see cref="IPromiseCacheObserver"/> that creates new cache entries from existing cache entries.
    /// </summary>
    /// <param name="createLookup">
    /// A delegate to create a lookup key from the cached value.
    /// </param>
    /// <param name="dataLoader">
    /// The data loader that observes the cache.
    /// </param>
    /// <typeparam name="TKey">
    /// The type of the lookup key.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The type of the cached value.
    /// </typeparam>
    /// <typeparam name="TObservedValue">
    /// The type of the observed value.
    /// </typeparam>
    /// <returns>
    /// Returns a new instance of <see cref="IPromiseCacheObserver"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Throws if <paramref name="createLookup"/> is <c>null</c> or
    /// if <paramref name="dataLoader"/> is <c>null</c>.
    /// </exception>
    public static IPromiseCacheObserver Create<TKey, TValue, TObservedValue>(
        Func<TObservedValue, KeyValuePair<TKey, TValue>?> createLookup,
        DataLoaderBase<TKey, TValue> dataLoader)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(createLookup);
        ArgumentNullException.ThrowIfNull(dataLoader);

        return new PromiseCacheObserver<TKey, TValue, TObservedValue>(createLookup, dataLoader.CacheKeyType);
    }
}

/// <summary>
/// The task cache observer allows to subscribe to a task cache
/// and create additional lookups for already cached tasks.
/// </summary>
/// <typeparam name="TValue">
/// The type of the cached value.
/// </typeparam>
public abstract class PromiseCacheObserver<TValue> : IPromiseCacheObserver
{
    private IDisposable? _session;
    private bool _disposed;

    public virtual void Accept(IPromiseCache cache, string? skipCacheKeyType)
    {
        _session?.Dispose();
        _session = cache.Subscribe<TValue>(OnNext, skipCacheKeyType);
    }

    /// <summary>
    /// The method is called when a new task is added to the cache.
    /// </summary>
    /// <param name="cache">The promise cache that the new entry was added to.</param>
    /// <param name="promise">The promise that was added to the cache.</param>
    public abstract void OnNext(IPromiseCache cache, Promise<TValue> promise);

    public void Dispose()
    {
        if (!_disposed)
        {
            _session?.Dispose();
            _disposed = true;
        }
    }
}

internal sealed class PromiseCacheObserver<TKey, TValue> : PromiseCacheObserver<TValue> where TKey : notnull
{
    private readonly Func<TValue, TKey> _createLookup;
    private readonly string _cacheKeyType;

    internal PromiseCacheObserver(Func<TValue, TKey> createLookup, string cacheKeyType)
    {
        _createLookup = createLookup ?? throw new ArgumentNullException(nameof(createLookup));
        _cacheKeyType = cacheKeyType ?? throw new ArgumentNullException(nameof(cacheKeyType));
    }

    public override void OnNext(IPromiseCache cache, Promise<TValue> promise)
    {
        var privateKey = _createLookup(promise.Task.Result);
        var cacheKey = new PromiseCacheKey(_cacheKeyType, privateKey);
        cache.TryAdd(cacheKey, promise);
    }
}

internal sealed class PromiseCacheObserver<TKey, TValue, TObservedValue>
    : PromiseCacheObserver<TObservedValue>
    where TKey : notnull
{
    private readonly Func<TObservedValue, KeyValuePair<TKey, TValue>?> _createLookup;
    private readonly string _cacheKeyType;

    internal PromiseCacheObserver(Func<TObservedValue, KeyValuePair<TKey, TValue>?> createLookup, string cacheKeyType)
    {
        _createLookup = createLookup ?? throw new ArgumentNullException(nameof(createLookup));
        _cacheKeyType = cacheKeyType ?? throw new ArgumentNullException(nameof(cacheKeyType));
    }

    public override void OnNext(IPromiseCache cache, Promise<TObservedValue> promise)
    {
        var observed = promise.Task.Result;
        var keyValuePair = _createLookup(observed);
        if (keyValuePair.HasValue)
        {
            var cacheKey = new PromiseCacheKey(_cacheKeyType, keyValuePair.Value.Key);
            var value = keyValuePair.Value.Value;

            // A clone of the observed value does not notify subscribers again.
            var cloned = IsObservedValue(value, observed);
            cache.TryAdd(cacheKey, Promise<TValue>.Create(value, cloned));
        }
    }

    private static bool IsObservedValue(TValue value, TObservedValue observed)
        => typeof(TValue) == typeof(TObservedValue)
            && (typeof(TValue).IsValueType
                ? EqualityComparer<TValue>.Default.Equals(value, (TValue)(object)observed!)
                : ReferenceEquals(value, observed));
}
