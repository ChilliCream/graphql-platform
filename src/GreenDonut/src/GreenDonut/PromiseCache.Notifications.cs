using System.Buffers;
using System.Collections.Immutable;

namespace GreenDonut;

public sealed partial class PromiseCache
{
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
        List<(object Item, ReplayAction Action)>? replay;
        lock (_sync)
        {
            if (generation != _generation)
            {
                return subscription;
            }

            replay = _replayBuffer;
            _replayBuffer = null;
            var targets = GetSubscriptionsUnsafe<T>().Add(subscription);
            _subscriptions[typeof(T)] = targets;
            foreach (var promise in _promises)
            {
                if (promise is Promise<T>)
                {
                    (replay ??= []).Add((promise, ReplayAction.Publish));
                }
            }

            if (_intercepted is not null)
            {
                foreach (var intercepted in _intercepted)
                {
                    if (_map?.TryGetValue(intercepted.Key, out var cached) == true
                        && cached == intercepted)
                    {
                        Collect(intercepted);
                    }
                }
            }

            var current = _head;
            while (current is not null)
            {
                Collect(current);
                current = current.Next;
                if (current == _head)
                {
                    break;
                }
            }

            void Collect(Entry candidate)
            {
                if (candidate is Entry<T> entry
                    && !entry.Promise.IsClone
                    && subscription.Accepts(entry.Key))
                {
                    var action = entry.Join(targets);
                    if (action != ReplayAction.Joined)
                    {
                        (replay ??= []).Add((entry, action));
                    }
                }
            }
        }

        if (replay is not null)
        {
            foreach (var (item, action) in replay)
            {
                if (item is Entry<T> entry)
                {
                    if (action == ReplayAction.Observe)
                    {
                        entry.Observe();
                    }
                    else if (entry.Promise.Task.IsCompletedSuccessfully)
                    {
                        subscription.OnCompleted(entry);
                    }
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

    private enum ReplayAction
    {
        Publish,
        Observe,
        Joined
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

        public bool Accepts(PromiseCacheKey key)
            => !string.Equals(skipCacheKeyType, key.Type, StringComparison.Ordinal);

        public void Publish(Promise<T> promise) => Publish(this, promise);

        public void Publish(IPromiseCache view, Promise<T> promise)
        {
            if (!_disposed && IsCurrent)
            {
                next(view, promise);
            }
        }

        public void OnCompleted(Entry<T> entry)
        {
            if (!_disposed && IsCurrent && entry.Promise.Task.Result is not null)
            {
                new Delivery<T>(Owner, entry, this).Send();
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
