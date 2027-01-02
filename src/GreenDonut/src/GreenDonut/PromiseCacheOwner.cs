namespace GreenDonut;

/// <summary>
/// Owns the <see cref="PromiseCache"/> of one scope. Disposing the owner clears the cache.
/// </summary>
public sealed class PromiseCacheOwner : IDisposable
{
    private const int DefaultCacheSize = 100_000;
    private readonly PromiseCache _cache;
    private bool _disposed;

    /// <summary>
    /// Creates a cache that holds up to 100,000 entries.
    /// </summary>
    /// <param name="interceptor">
    /// The interceptor of the cache, or <c>null</c> for a cache without one.
    /// </param>
    public PromiseCacheOwner(IPromiseCacheInterceptor? interceptor = null)
        : this(DefaultCacheSize, interceptor)
    {
    }

    /// <summary>
    /// Creates a cache of the given size.
    /// </summary>
    /// <param name="cacheSize">
    /// The maximum number of entries in the cache. The minimum is 10.
    /// </param>
    /// <param name="interceptor">
    /// The interceptor of the cache, or <c>null</c> for a cache without one.
    /// </param>
    public PromiseCacheOwner(int cacheSize, IPromiseCacheInterceptor? interceptor = null)
    {
        _cache = new PromiseCache(cacheSize) { Interceptor = interceptor };
    }

    /// <summary>
    /// Gets the owned cache.
    /// </summary>
    public IPromiseCache Cache => _cache;

    /// <summary>
    /// Clears the cache, which ends its subscriptions and cancels its pending tasks, except those
    /// that an interceptor provided.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _cache.Interceptor = null;
            _cache.Clear();
            _disposed = true;
        }
    }
}
