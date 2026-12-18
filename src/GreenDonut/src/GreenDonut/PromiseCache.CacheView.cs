namespace GreenDonut;

public sealed partial class PromiseCache
{
    // A view changes the cache only while the cache is in the generation the view belongs to.
    private abstract class CacheView(PromiseCache owner, int generation) : IPromiseCache
    {
        protected PromiseCache Owner => owner;

        protected bool IsCurrent => generation == owner._generation;

        public int Size => owner.Size;

        public int Usage => IsCurrent ? owner.Usage : 0;

        public Task<T> GetOrAddTask<T>(
            PromiseCacheKey key,
            Func<PromiseCacheKey, Promise<T>> createPromise)
            => owner.GetOrAddTask(key, createPromise, generation);

        public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise)
            => owner.TryAdd(key, promise, generation, Track(key));

        public bool TryAdd<T>(PromiseCacheKey key, Func<Promise<T>> createPromise)
            => owner.TryAdd(key, createPromise, generation, Track(key));

        protected virtual Entry? Track(PromiseCacheKey key) => null;

        public bool TryRemove(PromiseCacheKey key) => owner.TryRemove(key, generation);

        public void Publish<T>(T value) => owner.Publish(value, generation);

        public void PublishMany<T>(ReadOnlySpan<T> values) => owner.PublishMany(values, generation);

        public IDisposable Subscribe<T>(
            Action<IPromiseCache, Promise<T>> next,
            string? skipCacheKeyType)
            => owner.Subscribe(next, skipCacheKeyType, generation);

        public void Clear() => owner.Clear(generation);
    }

    // The cache key types that a transformed value was propagated through.
    private sealed class LookupSource(string type, LookupSource? parent)
    {
        public string Type { get; } = type;

        public LookupSource? Parent { get; } = parent;

        public bool Contains(string type)
        {
            for (var current = this; current is not null; current = current.Parent)
            {
                if (current.Type == type)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class Lookup<T>(PromiseCacheKey key, Delivery<T> delivery, Lookup<T>? next)
    {
        public PromiseCacheKey Key { get; } = key;

        public Delivery<T> Delivery { get; } = delivery;

        public Lookup<T>? Next { get; } = next;
    }

    private sealed class Delivery<T>(
        PromiseCache owner,
        Entry<T> entry,
        Subscription<T> subscription)
        : CacheView(owner, entry.Generation)
    {
        protected override Entry Track(PromiseCacheKey key)
        {
            lock (Owner._sync)
            {
                if (IsCurrent)
                {
                    entry.AddLookupUnsafe(key, this, Owner);
                }
            }

            return entry;
        }

        public void Redeliver()
            => entry.Promise.Task.ContinueWith(
                static (_, state) => ((Delivery<T>)state!).Send(),
                this,
                TaskContinuationOptions.OnlyOnRanToCompletion);

        public void Send() => subscription.Publish(this, entry.Promise.Clone());
    }
}
