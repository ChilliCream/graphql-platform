using System.Collections.Immutable;

namespace GreenDonut;

public sealed partial class PromiseCache
{
    private abstract class Entry(int generation, PromiseCacheKey key, LookupSource? source)
    {
        public int Generation { get; } = generation;

        public PromiseCacheKey Key { get; } = key;

        public LookupSource? Source { get; } = source;

        public Entry? Next { get; set; }

        public Entry? Previous { get; set; }

        public abstract void TryCancel();
    }

    private sealed class Entry<T>(
        int generation,
        PromiseCacheKey key,
        Promise<T> promise,
        LookupSource? source)
        : Entry(generation, key, source)
    {
        private volatile Lookup<T>? _lookups;
        private volatile int _lookupsCheckedAt;

        // Default until observed, the subscriptions the pending continuation notifies,
        // then empty once it has notified them.
        private ImmutableArray<Subscription> _targets;

        public Promise<T> Promise { get; } = promise;

        public override void TryCancel() => Promise.TryCancel();

        public bool HasLookupsToCheck(PromiseCache cache)
            => _lookups is not null && _lookupsCheckedAt != cache._removals;

        public Lookup<T>? CheckLookupsUnsafe(PromiseCache cache)
        {
            if (!HasLookupsToCheck(cache))
            {
                return null;
            }

            _lookupsCheckedAt = cache._removals;
            return _lookups;
        }

        public void AddLookupUnsafe(PromiseCacheKey key, Delivery<T> delivery, PromiseCache cache)
        {
            for (var lookup = _lookups; lookup is not null; lookup = lookup.Next)
            {
                if (lookup.Delivery == delivery && lookup.Key == key)
                {
                    return;
                }
            }

            if (_lookups is null)
            {
                _lookupsCheckedAt = cache._removals;
            }

            _lookups = new Lookup<T>(key, delivery, _lookups);
        }

        public bool Capture(ImmutableArray<Subscription> targets)
        {
            foreach (Subscription<T> target in targets)
            {
                if (target.Accepts(Key))
                {
                    _targets = targets;
                    return true;
                }
            }

            return false;
        }

        // Adds the targets to the pending continuation or returns how the caller delivers instead.
        public ReplayAction Join(ImmutableArray<Subscription> targets)
        {
            if (Promise.Task.IsCompleted)
            {
                return ReplayAction.Publish;
            }

            var current = _targets;
            if (current.IsDefault)
            {
                _targets = targets;
                return ReplayAction.Observe;
            }

            if (current.IsEmpty
                || ImmutableInterlocked.InterlockedCompareExchange(
                    ref _targets,
                    targets,
                    current) != current)
            {
                return ReplayAction.Publish;
            }

            return ReplayAction.Joined;
        }

        public void Observe()
            => Promise.Task.ContinueWith(
                static (_, state) => ((Entry<T>)state!).Dispatch(),
                this,
                TaskContinuationOptions.OnlyOnRanToCompletion);

        private void Dispatch()
        {
            var targets = ImmutableInterlocked.InterlockedExchange(ref _targets, []);
            foreach (Subscription<T> target in targets)
            {
                if (target.Accepts(Key))
                {
                    target.OnCompleted(this);
                }
            }
        }
    }
}
