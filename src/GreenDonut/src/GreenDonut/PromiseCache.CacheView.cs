namespace GreenDonut;

public sealed partial class PromiseCache
{
    // Subscribers can write through this view only during the generation that notified them.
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

    private sealed class LookupSource(string type, LookupSource? parent)
    {
        public readonly string Type = type;
        public readonly LookupSource? Parent = parent;
    }

    private sealed class Lookup<T>(PromiseCacheKey key, Delivery<T> view, Lookup<T>? next)
    {
        public readonly PromiseCacheKey Key = key;
        public readonly Delivery<T> View = view;
        public readonly Lookup<T>? Next = next;
    }

    private sealed class Delivery<T>(Entry<T> entry, Subscription<T> subscription)
        : CacheView(entry.Owner, entry.Generation)
    {
        protected override Entry Track(PromiseCacheKey key)
        {
            lock (Owner._sync)
            {
                if (!IsCurrent)
                {
                    return entry;
                }

                for (var item = entry.Lookups; item is not null; item = item.Next)
                {
                    if (item.View == this && item.Key == key)
                    {
                        return entry;
                    }
                }

                if (entry.Lookups is null)
                {
                    entry.CheckedAt = Owner._removals;
                }

                entry.Lookups = new Lookup<T>(key, this, entry.Lookups);
            }

            return entry;
        }

        public void Refresh()
            => entry.Promise.Task.ContinueWith(
                static (_, state) => ((Delivery<T>)state!).Send(),
                this,
                TaskContinuationOptions.OnlyOnRanToCompletion);

        public void Send() => subscription.Publish(this, entry.Promise.Clone());
    }
}
