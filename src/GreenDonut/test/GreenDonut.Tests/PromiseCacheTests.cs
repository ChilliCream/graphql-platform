using System.Collections.Concurrent;

namespace GreenDonut;

public sealed class PromiseCacheTests
{
    [Fact(DisplayName = "Constructor: Should not throw any exception")]
    public void ConstructorNoException()
    {
        // arrange
        const int cacheSize = 1;

        // act
        // ReSharper disable once ObjectCreationAsStatement
        void Verify() => new PromiseCache(cacheSize);

        // assert
        Assert.Null(Record.Exception(Verify));
    }

    [InlineData(0, 10)]
    [InlineData(1, 10)]
    [InlineData(10, 10)]
    [InlineData(100, 100)]
    [InlineData(1000, 1000)]
    [Theory(DisplayName = "Size: Should return the expected cache size")]
    public void Size(int cacheSize, int expectedCacheSize)
    {
        // arrange
        var cache = new PromiseCache(cacheSize);

        // act
        var result = cache.Size;

        // assert
        Assert.Equal(expectedCacheSize, result);
    }

    [InlineData(new[] { "Foo" }, 1)]
    [InlineData(new[] { "Foo", "Bar" }, 2)]
    [InlineData(new[] { "Foo", "Bar", "Baz" }, 3)]
    [InlineData(new[] { "Foo", "Bar", "Baz", "Qux", "Quux", "Corge",
        "Grault", "Graply", "Waldo", "Fred", "Plugh", "xyzzy" }, 10)]
    [Theory(DisplayName = "Usage: Should return the expected cache usage")]
    public void Usage(string[] values, int expectedUsage)
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);

        foreach (var value in values)
        {
            cache.TryAdd(new PromiseCacheKey("a", $"Key:{value}"), new Promise<string>(value));
        }

        // act
        var result = cache.Usage;

        // assert
        Assert.Equal(expectedUsage, result);
    }

    [Fact(DisplayName = "Clear: Should not throw any exception")]
    public void ClearNoException()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);

        // act
        void Verify() => cache.Clear();

        // assert
        Assert.Null(Record.Exception(Verify));
    }

    [Fact(DisplayName = "Clear: Should clear empty cache")]
    public void ClearEmptyCache()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);

        // act
        cache.Clear();

        // assert
        Assert.Equal(0, cache.Usage);
    }

    [Fact(DisplayName = "Clear: Should remove all entries from the cache")]
    public void ClearAllEntries()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);

        cache.TryAdd(new PromiseCacheKey("a", "Foo"), new Promise<string>("Bar"));
        cache.TryAdd(new PromiseCacheKey("a", "Bar"), new Promise<string>("Baz"));

        // act
        cache.Clear();

        // assert
        Assert.Equal(0, cache.Usage);
    }

    [Fact(DisplayName = "Remove: Should not throw any exception")]
    public void RemoveNoException()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);
        const string key = "Foo";

        // act
        bool Verify() => cache.TryRemove(new("a", key));

        // assert
        Assert.False(Verify());
    }

    [Fact(DisplayName = "Remove: Should remove an existing entry")]
    public void RemoveEntry()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);
        var key = new PromiseCacheKey("a", "Foo");
        var value = Task.FromResult("Bar");

        cache.TryAdd(key, new Promise<string>(value));

        // act
        cache.TryRemove(key);

        // assert
        var retrieved = cache.GetOrAddTask(key, _ => new Promise<string>("Baz"));
        Assert.NotSame(value, retrieved);
    }

    [Fact(DisplayName = "TryAdd: Should throw an argument null exception for value")]
    public void TryAddValueNull()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);
        var key = new PromiseCacheKey("a", "Foo");

        // act
        void Verify() => cache.TryAdd(key, default(Promise<string>));

        // assert
        Assert.Throws<ArgumentNullException>("promise", Verify);
    }

    [Fact(DisplayName = "TryAdd: Should result in a new cache entry")]
    public void TryAddNewCacheEntry()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);
        var key = new PromiseCacheKey("a", "Foo");
        var expected = new Promise<string>("Bar");

        // act
        var added = cache.TryAdd(key, expected);

        // assert
        var resolved = cache.GetOrAddTask(key, _ => new Promise<string>("Baz"));

        Assert.True(added);
        Assert.Equal(expected.Task, resolved);
    }

    [Fact(DisplayName = "TryAdd: Should result in a new cache entry and use the factory")]
    public void TryAddNewCacheEntryWithFactory()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);
        var key = new PromiseCacheKey("a", "Foo");
        var expected = new Promise<string>(Task.FromResult("Bar"));

        // act
        var added = cache.TryAdd(key, () => expected);

        // assert
        var resolved = cache.GetOrAddTask(key, _ => new Promise<string>(Task.FromResult("Baz")));

        Assert.True(added);
        Assert.Same(expected.Task, resolved);
    }

    [Fact(DisplayName = "TryAdd: Should result in 'Bar'")]
    public void TryAddTwice()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);
        var key = new PromiseCacheKey("a", "Foo");
        var expected = Task.FromResult("Bar");
        var another = Task.FromResult("Baz");

        // act
        var addedFirst = cache.TryAdd(key, new Promise<string>(expected));
        var addedSecond = cache.TryAdd(key, new Promise<string>(another));

        // assert
        var resolved = cache.GetOrAddTask(key, _ => new Promise<string>(Task.FromResult("Quox")));

        Assert.True(addedFirst);
        Assert.False(addedSecond);
        Assert.Same(expected, resolved);
    }

    [Fact(DisplayName = "GetOrAddTask: Should return new item if nothing is cached")]
    public async Task GetOrAddTaskWhenNothingIsCached()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);
        var key = new PromiseCacheKey("a", "Foo");

        // act
        var resolved = cache.GetOrAddTask(key, _ => new Promise<string>(Task.FromResult("Quox")));

        // assert
        Assert.Equal("Quox", await resolved);
    }

    [Fact(DisplayName = "TryGetValue (String): Should return one result")]
    public async Task GetOrAddTaskWhenNothingIsCached_IntegerKey()
    {
        // arrange
        const int cacheSize = 10;
        var cache = new PromiseCache(cacheSize);
        var key = new PromiseCacheKey("a", 1);

        // act
        var resolved = cache.GetOrAddTask(key, _ => new Promise<string>(Task.FromResult("Quox")));

        // assert
        Assert.Equal("Quox", await resolved);
    }

    [Fact]
    public async Task GetOrAddTask_When_SecondLevelEntry_Exists()
    {
        // arrange
        const int cacheSize = 10;
        var secondLevel = new SecondLevelCache();
        var cache = new PromiseCache(cacheSize) { Interceptor = secondLevel };
        var key = new PromiseCacheKey("abc", "abc");

        // act
        var resolved = cache.GetOrAddTask(key, _ => new Promise<string>(Task.FromResult("Quox")));

        // assert
        Assert.Equal("def", await resolved);
    }

    [Fact]
    public async Task GetOrAddTask_When_SecondLevelEntry_Not_Exists()
    {
        // arrange
        const int cacheSize = 10;
        var secondLevel = new SecondLevelCache();
        var cache = new PromiseCache(cacheSize) { Interceptor = secondLevel };
        var key = new PromiseCacheKey("abc", "123");

        // act
        await cache.GetOrAddTask(key, _ => new Promise<string>(Task.FromResult("quox")));

        // assert
        var secondLevelEntry = (Task<string>)secondLevel.Cache[key];
        Assert.Equal("quox", await secondLevelEntry);
    }

    [Fact]
    public async Task TryAddTask_To_SecondLevelCache_1()
    {
        // arrange
        const int cacheSize = 10;
        var secondLevel = new SecondLevelCache();
        var cache = new PromiseCache(cacheSize) { Interceptor = secondLevel };
        var key = new PromiseCacheKey("abc", "123");

        // act
        cache.TryAdd(key, () => new Promise<string>(Task.FromResult("quox")));

        // assert
        var secondLevelEntry = (Task<string>)secondLevel.Cache[key];
        Assert.Equal("quox", await secondLevelEntry);
    }

    [Fact]
    public async Task TryAddTask_To_SecondLevelCache_2()
    {
        // arrange
        const int cacheSize = 10;
        var secondLevel = new SecondLevelCache();
        var cache = new PromiseCache(cacheSize) { Interceptor = secondLevel };
        var key = new PromiseCacheKey("abc", "123");

        // act
        cache.TryAdd(key, new Promise<string>(Task.FromResult("quox")));

        // assert
        var secondLevelEntry = (Task<string>)secondLevel.Cache[key];
        Assert.Equal("quox", await secondLevelEntry);
    }

    [Fact]
    public void GetOrAddTask_Should_KeepInterceptedEntry_When_CapacityIsExceeded()
    {
        // arrange
        var cache = new PromiseCache(10) { Interceptor = new PassThrough() };
        var key = new PromiseCacheKey("a", 1);
        var first = cache.GetOrAddTask(key, _ => new Promise<string>("value"));
        for (var i = 0; i < 11; i++)
        {
            cache.TryAdd(new PromiseCacheKey("b", i), Promise<int>.Create(i));
        }

        // act
        var second = cache.GetOrAddTask(key, _ => new Promise<string>("other"));

        // assert
        Assert.Same(first, second);
        Assert.Equal(10, cache.Usage);
    }

    [Fact]
    public void GetOrAddTask_Should_NotifyOnce_When_KeyIsReadAgain()
    {
        // arrange
        var scheduler = new DeferredTaskScheduler();
        var cache = new PromiseCache(10);
        var key = new PromiseCacheKey("a", 1);
        var observed = new List<string>();
        using var subscription = cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);

        // act
        scheduler.Run(() =>
        {
            cache.GetOrAddTask(key, _ => new Promise<string>("value"));
            cache.GetOrAddTask(key, _ => new Promise<string>("other"));
            return cache.GetOrAddTask(key, _ => new Promise<string>("other"));
        });
        scheduler.RunPending();

        // assert
        Assert.Equal(["value"], observed);
    }

    [Fact]
    public void GetOrAddTask_Should_NotifyOnce_When_PendingPromiseIsReadRepeatedly()
    {
        // arrange
        var cache = new PromiseCache(10);
        var scheduler = new DeferredTaskScheduler();
        var key = new PromiseCacheKey("a", 1);
        var promise = Promise<string>.Create();
        var observed = new List<string>();
        using var subscription = cache.Subscribe<string>(
            (_, value) => observed.Add(value.Task.Result),
            skipCacheKeyType: null);

        // act
        var first = scheduler.Run(() => cache.GetOrAddTask(key, _ => promise));
        var second = scheduler.Run(
            () => cache.GetOrAddTask(key, _ => new Promise<string>("other")));
        promise.TrySetResult("value");
        scheduler.RunPending();

        // assert
        Assert.Same(first, second);
        Assert.Equal(["value"], observed);
    }

    [Fact]
    public async Task GetOrAddTask_Should_UseWinningTask_When_AnotherInsertionWins()
    {
        // arrange
        var scheduler = new DeferredTaskScheduler();
        var cache = new PromiseCache(10);
        var key = new PromiseCacheKey("a", 1);
        var observed = new List<string>();
        using var subscription = cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);

        // act
        var result = await scheduler.Run(() => cache.GetOrAddTask(key, _ =>
        {
            cache.TryAdd(key, new Promise<string>("winner"));
            return new Promise<string>("loser");
        }));
        scheduler.RunPending();

        // assert
        Assert.Equal("winner", result);
        Assert.Equal(1, cache.Usage);
        Assert.Equal(["winner"], observed);
    }

    [Fact]
    public void TryAdd_Should_NotifyOnlyWinner_When_AnotherInsertionWins()
    {
        // arrange
        var scheduler = new DeferredTaskScheduler();
        var cache = new PromiseCache(10);
        var key = new PromiseCacheKey("a", 1);
        var observed = new List<string>();
        var replayed = new List<string>();
        using var first = cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);

        // act
        var added = scheduler.Run(() => cache.TryAdd(key, () =>
        {
            cache.TryAdd(key, new Promise<string>("winner"));
            return new Promise<string>("loser");
        }));
        scheduler.RunPending();
        using var second = cache.Subscribe<string>(
            (_, promise) => replayed.Add(promise.Task.Result),
            skipCacheKeyType: null);

        // assert
        Assert.False(added);
        Assert.Equal(1, cache.Usage);
        Assert.Equal(["winner"], observed);
        Assert.Equal(["winner"], replayed);
    }

    [Fact]
    public async Task TryAdd_Should_DiscardCandidate_When_CacheClearsDuringFactory()
    {
        // arrange
        var cache = new PromiseCache(10);
        var key = new PromiseCacheKey("a", 1);

        // act
        var added = cache.TryAdd(key, () =>
        {
            cache.Clear();
            return new Promise<string>("stale");
        });
        var result = await cache.GetOrAddTask(key, _ => new Promise<string>("fresh"));

        // assert
        Assert.False(added);
        Assert.Equal("fresh", result);
        Assert.Equal(1, cache.Usage);
    }

    [Fact]
    public void TryAdd_Should_SkipContinuation_When_NoSubscriberMatches()
    {
        // arrange
        var cache = new PromiseCache(10);
        var scheduler = new DeferredTaskScheduler();
        var observed = new List<string>();
        using var subscription = cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: "a");

        // act
        scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("a", 1), new Promise<string>("skip")));
        scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("b", 1), new Promise<int>(1)));
        using var late = cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);

        // assert
        Assert.Equal(0, scheduler.PendingCount);
        Assert.Equal(["skip"], observed);
    }

    [Fact]
    public void TryAdd_Should_QueueOneNotification_When_SeveralSubscribersObserveTheSameType()
    {
        // arrange
        var scheduler = new DeferredTaskScheduler();
        var cache = new PromiseCache(10);
        var observed = new List<string>();
        using var first = cache.Subscribe<string>(
            (_, promise) => observed.Add("first " + promise.Task.Result),
            skipCacheKeyType: null);
        using var second = cache.Subscribe<string>(
            (_, promise) => observed.Add("second " + promise.Task.Result),
            skipCacheKeyType: null);
        using var skipped = cache.Subscribe<string>(
            (_, promise) => observed.Add("skipped " + promise.Task.Result),
            skipCacheKeyType: "a");

        // act
        scheduler.Run(
            () => cache.TryAdd(new PromiseCacheKey("a", 1), new Promise<string>("value")));
        var queued = scheduler.RunPending();

        // assert
        Assert.Equal(1, queued);
        Assert.Equal(["first value", "second value"], observed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Subscribe_Should_NotifyOnce_When_CompletionOverlapsReplay(bool completeBeforeSubscribe)
    {
        // arrange
        var scheduler = new DeferredTaskScheduler();
        var cache = new PromiseCache(10);
        var promise = Promise<string>.Create();
        var early = new List<string>();
        var late = new List<string>();
        using var first = cache.Subscribe<string>(
            (_, value) => early.Add(value.Task.Result),
            skipCacheKeyType: null);
        scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("a", 1), promise));
        if (completeBeforeSubscribe)
        {
            promise.TrySetResult("value");
        }

        // act
        using var second = scheduler.Run(() => cache.Subscribe<string>(
            (_, value) => late.Add(value.Task.Result),
            skipCacheKeyType: null));
        if (!completeBeforeSubscribe)
        {
            promise.TrySetResult("value");
        }

        scheduler.RunPending();

        // assert
        Assert.Equal(["value"], early);
        Assert.Equal(["value"], late);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 3)]
    [InlineData(4, 0)]
    public void Subscribe_Should_ShareNotification_When_SubscriptionsOverlapPendingLoad(
        int early,
        int late)
    {
        // arrange
        var scheduler = new DeferredTaskScheduler();
        var cache = new PromiseCache(10);
        var promise = Promise<string>.Create();
        var count = 0;
        for (var i = 0; i < early; i++)
        {
            cache.Subscribe<string>((_, _) => count++, null);
        }

        scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("a", 1), promise));
        for (var i = 0; i < late; i++)
        {
            scheduler.Run(() => cache.Subscribe<string>((_, _) => count++, null));
        }

        // act
        promise.TrySetResult("value");
        var continuations = scheduler.RunPending();

        // assert
        Assert.Equal(4, count);
        Assert.Equal(1, continuations);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverOncePerSubscriber_When_CompletionRacesWithReplay()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var counts = new int[512, 4];
        var notifications = new List<Task>();

        // act
        for (var i = 0; i < counts.GetLength(0); i++)
        {
            var cache = new PromiseCache(10);
            var promise = Promise<int>.Create();
            cache.TryAdd(new PromiseCacheKey("a", i), promise);
            var row = i;
            var delivered = new TaskCompletionSource[4];
            for (var j = 0; j < delivered.Length; j++)
            {
                delivered[j] = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                notifications.Add(delivered[j].Task);
            }

            Parallel.Invoke(
                () => promise.TrySetResult(row),
                () => Subscribe(0),
                () => Subscribe(1),
                () => Subscribe(2),
                () => Subscribe(3));

            void Subscribe(int column)
            {
                cache.Subscribe<int>(
                    (_, value) =>
                    {
                        Interlocked.Increment(ref counts[value.Task.Result, column]);
                        delivered[column].TrySetResult();
                    },
                    null);
            }
        }

        await Task.WhenAll(notifications).WaitAsync(TimeSpan.FromSeconds(10), ct);

        // assert
        Assert.Equal(Enumerable.Repeat(1, counts.Length), counts.Cast<int>());
    }

    [Fact]
    public void Subscribe_Should_SkipNullValues_When_ValuesArePublished()
    {
        // arrange
        var cache = new PromiseCache(10);
        cache.PublishMany(["a", null]);
        var observed = new List<string?>();
        using var subscription = cache.Subscribe<string?>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);

        // act
        cache.Publish<string?>(null);
        cache.Publish<string?>("b");

        // assert
        Assert.Equal(["a", "b"], observed);
    }

    [Fact]
    public void Clear_Should_DropNotification_When_PromiseWasAddedBeforeClear()
    {
        // arrange
        var scheduler = new DeferredTaskScheduler();
        var cache = new PromiseCache(10);
        var observed = new List<string>();
        using var original = cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);
        scheduler.Run(
            () => cache.TryAdd(new PromiseCacheKey("a", 1), new Promise<string>("stale")));
        cache.Clear();
        using var subscription = cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);
        scheduler.Run(
            () => cache.TryAdd(new PromiseCacheKey("a", 2), new Promise<string>("fresh")));

        // act
        var queued = scheduler.RunPending();

        // assert
        Assert.Equal(2, queued);
        Assert.Equal(["fresh"], observed);
    }

    [Fact]
    public async Task Clear_Should_PreventStaleWrites_When_NotificationIsAlreadyRunning()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var cache = new PromiseCache(10);
        var scheduler = new DeferredTaskScheduler();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var added = true;
        using var subscription = cache.Subscribe<string>(
            (owner, promise) =>
            {
                started.SetResult();
                resume.Wait(ct);
                added = owner.TryAdd(new PromiseCacheKey("b", 1), promise);
            },
            skipCacheKeyType: null);
        scheduler.Run(
            () => cache.TryAdd(new PromiseCacheKey("a", 1), new Promise<string>("stale")));

        // act
        var notification = Task.Run(scheduler.RunPending, ct);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            await Task.Run(cache.Clear, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        finally
        {
            resume.Set();
            await notification;
        }

        // assert
        Assert.False(added);
        Assert.Equal(0, cache.Usage);
    }

    [Fact]
    public async Task Clear_Should_LeaveSharedTaskRunning_When_SecondLevelCacheOwnsPromise()
    {
        // arrange
        var interceptor = new SharedPromises();
        var first = new PromiseCache(10) { Interceptor = interceptor };
        var second = new PromiseCache(10) { Interceptor = interceptor };
        var key = new PromiseCacheKey("a", 1);
        var promise = Promise<string>.Create();
        var original = first.GetOrAddTask(key, _ => promise);
        var shared = second.GetOrAddTask(key, _ => Promise<string>.Create());

        // act
        first.Clear();
        promise.TrySetResult("shared");
        var value = await shared;

        // assert
        Assert.Same(original, shared);
        Assert.Equal("shared", value);
    }

    [Fact]
    public void Dispose_Should_LeaveNewSubscriptionsIntact_When_OldSubscriptionOutlivesClear()
    {
        // arrange
        var cache = new PromiseCache(10);
        var observed = new List<string>();
        var stale = cache.Subscribe<string>(
            (_, promise) => observed.Add("old " + promise.Task.Result),
            skipCacheKeyType: null);
        cache.Clear();

        // act
        stale.Dispose();
        using var current = cache.Subscribe<string>(
            (_, promise) => observed.Add("new " + promise.Task.Result),
            skipCacheKeyType: null);
        cache.Publish("value");

        // assert
        Assert.Equal(["new value"], observed);
    }

    public class SecondLevelCache : IPromiseCacheInterceptor
    {
        private readonly ConcurrentDictionary<PromiseCacheKey, Task> _cache = new()
        {
            [new PromiseCacheKey("abc", "abc")] = Task.FromResult("def")
        };

        public ConcurrentDictionary<PromiseCacheKey, Task> Cache => _cache;

        public Promise<T> GetOrAddPromise<T>(PromiseCacheKey key, Func<PromiseCacheKey, Promise<T>> createPromise)
        {
            var entry = _cache.GetOrAdd(key, _ => createPromise(key).Task);
            return new Promise<T>((Task<T>)entry);
        }

        public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise)
            => _cache.TryAdd(key, promise.Task);
    }

    private sealed class PassThrough : IPromiseCacheInterceptor
    {
        public Promise<T> GetOrAddPromise<T>(
            PromiseCacheKey key,
            Func<PromiseCacheKey, Promise<T>> createPromise)
            => createPromise(key);

        public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise) => false;
    }

    private sealed class SharedPromises : IPromiseCacheInterceptor
    {
        private readonly ConcurrentDictionary<PromiseCacheKey, IPromise> _promises = new();

        public Promise<T> GetOrAddPromise<T>(
            PromiseCacheKey key,
            Func<PromiseCacheKey, Promise<T>> createPromise)
            => (Promise<T>)_promises.GetOrAdd(key, k => createPromise(k));

        public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise)
            => _promises.TryAdd(key, promise);
    }
}
