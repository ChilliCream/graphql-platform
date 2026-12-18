using System.Collections.Immutable;

namespace GreenDonut;

public sealed partial class PromiseCache
{
    private abstract class Entry(
        PromiseCache owner,
        int generation,
        PromiseCacheKey key)
    {
        public readonly PromiseCache Owner = owner;
        public readonly int Generation = generation;
        public readonly PromiseCacheKey Key = key;
        public LookupSource? Source;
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
        public volatile Lookup<T>? Lookups;
        public volatile int CheckedAt;

        private ImmutableArray<Subscription> _targets;

        public override void TryCancel() => Promise.TryCancel();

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

        // A pending entry shares a single continuation. A completed dispatch needs a direct replay.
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
                || ImmutableInterlocked.InterlockedCompareExchange(ref _targets, targets, current) != current)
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
