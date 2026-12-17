using Microsoft.Extensions.DependencyInjection;

namespace GreenDonut;

public class PromiseCacheNotificationTests
{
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
        var second = scheduler.Run(() => cache.GetOrAddTask(key, _ => new Promise<string>("other")));
        promise.TrySetResult("value");
        scheduler.RunPending();

        // assert
        Assert.Same(first, second);
        Assert.Equal(["value"], observed);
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
        scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("a", 1), new Promise<string>("value")));
        var queued = scheduler.RunPending();

        // assert
        Assert.Equal(1, queued);
        Assert.Equal(["first value", "second value"], observed);
    }

    [Fact]
    public async Task LoadAsync_Should_PropagateTransformedValues_When_LookupsUseDifferentTypes()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var cache = new PromiseCache(10);
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        var options = new DataLoaderOptions { Cache = cache };
        var names = new DataLoader<int, string>((_, _, _) => default, batches, options);
        var lengths = new DataLoader<string, int>((_, _, _) => default, batches, options);
        using var toName = PromiseCacheObserver.Create<int, string, Organization>(
            row => new KeyValuePair<int, string>(row.Id, row.Name),
            names);
        using var toLength = PromiseCacheObserver.Create<string, int, string>(
            name => new KeyValuePair<string, int>(name, name.Length),
            lengths);
        toName.Accept(names);
        toLength.Accept(lengths);

        // act
        scheduler.Run(() => cache.TryAdd(
            new PromiseCacheKey("source", 1),
            new Promise<Organization>(new Organization(1, "org-1", 1))));
        scheduler.RunPending();
        scheduler.RunPending();
        var name = names.LoadAsync(1, ct);
        var length = lengths.LoadAsync("org-1", ct);
        await batches.DispatchAsync();

        // assert
        Assert.Equal("org-1", await name);
        Assert.Equal(5, await length);
        Assert.Equal(0, scheduler.PendingCount);
    }

    [Fact]
    public void TryAdd_Should_StopPropagation_When_TransformedLookupsReturnToTheFirstLoader()
    {
        // arrange
        var cache = new PromiseCache(10);
        var scheduler = new DeferredTaskScheduler();
        var options = new DataLoaderOptions { Cache = cache };
        var batches = new ManualBatchScheduler();
        var names = new DataLoader<int, string>((_, _, _) => default, batches, options);
        var lengths = new DataLoader<string, int>((_, _, _) => default, batches, options);
        using var toLength = PromiseCacheObserver.Create<string, int, string>(
            name => new KeyValuePair<string, int>(name, name.Length),
            lengths);
        using var toName = PromiseCacheObserver.Create<int, string, int>(
            length => new KeyValuePair<int, string>(length, new string('a', length + 1)),
            names);
        toLength.Accept(lengths);
        toName.Accept(names);

        // act
        scheduler.Run(() => cache.TryAdd(
            new PromiseCacheKey(names.CacheKeyType, 0),
            new Promise<string>("a")));
        scheduler.RunPending();
        scheduler.RunPending();

        // assert
        Assert.Equal(3, cache.Usage);
        Assert.Equal(0, scheduler.PendingCount);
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
        scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("a", 1), new Promise<string>("stale")));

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadAsync_Should_FetchCurrentValue_When_ScopesReuseTheCache(
        bool useKeyValuePairLookups)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore { UseKeyValuePairLookups = useKeyValuePairLookups };
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        await using var services = new ServiceCollection()
            .AddSingleton(store)
            .AddSingleton<IBatchScheduler>(batches)
            .AddSingleton(PromiseCachePool.Create(cacheSize: 100, maximumRetained: 1))
            .AddDataLoader<OrganizationByIdDataLoader>()
            .AddDataLoader<OrganizationByNameDataLoader>()
            .BuildServiceProvider();

        IPromiseCache? firstCache;
        using (var scope = services.CreateScope())
        {
            var byId = scope.ServiceProvider.GetRequiredService<OrganizationByIdDataLoader>();
            var byName = scope.ServiceProvider.GetRequiredService<OrganizationByNameDataLoader>();
            firstCache = byId.Cache;
            var (id, name) = scheduler.Run(
                () => (byId.LoadAsync(1, ct), byName.LoadAsync("org-1", ct)));
            await batches.DispatchAsync();
            await id;
            await name;
        }

        store.Version = 2;
        using var second = services.CreateScope();
        var current = second.ServiceProvider.GetRequiredService<OrganizationByIdDataLoader>();

        // act
        var queued = scheduler.RunPending();
        var result = current.LoadAsync(1, ct);
        await batches.DispatchAsync();

        // assert
        Assert.Same(firstCache, current.Cache);
        Assert.Equal(2, queued);
        Assert.Equal(new Organization(1, "org-1", 2), await result);
        Assert.Equal(3, store.FetchCount);
        Assert.Equal(0, store.LookupCount);
    }

    [Fact]
    public async Task LoadAsync_Should_StopNotifyingObservers_When_KeyValuePairLookupsObserveEachOther()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore { UseKeyValuePairLookups = true };
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        var options = new DataLoaderOptions { Cache = new PromiseCache(100) };
        var byId = new OrganizationByIdDataLoader(store, batches, options);
        var byName = new OrganizationByNameDataLoader(store, batches, options);
        var (id, name) = scheduler.Run(
            () => (byId.LoadAsync(1, ct), byName.LoadAsync("org-1", ct)));
        await batches.DispatchAsync();
        await id;
        await name;

        // act
        var queued = scheduler.RunPending();

        // assert
        Assert.Equal(2, queued);
        Assert.Equal(0, scheduler.PendingCount);
        Assert.Equal(2, store.LookupCount);
    }

    [Fact]
    public async Task LoadAsync_Should_StopPropagation_When_MutualLookupsExceedCacheCapacity()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore { UseKeyValuePairLookups = true };
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        var cache = new PromiseCache(10);
        var options = new DataLoaderOptions { Cache = cache };
        var byId = new OrganizationByIdDataLoader(store, batches, options);
        _ = new OrganizationByNameDataLoader(store, batches, options);
        var result = scheduler.Run(() => byId.LoadAsync([1, 2, 3, 4, 5, 6], ct));
        await batches.DispatchAsync();
        await result;

        // act
        scheduler.RunPending();

        // assert
        Assert.Equal(10, cache.Usage);
        Assert.Equal(6, store.LookupCount);
        Assert.Equal(0, scheduler.PendingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadAsync_Should_PreserveBatchKeys_When_LookupSubscribesAfterInterceptedLoad(
        bool useKeyValuePairLookups)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore { UseKeyValuePairLookups = useKeyValuePairLookups };
        var batches = new ManualBatchScheduler();
        var cache = new PromiseCache(10) { Interceptor = new PromiseCacheTests.SecondLevelCache() };
        var options = new DataLoaderOptions { Cache = cache, MaxBatchSize = 2 };
        var byId = new OrganizationByIdDataLoader(store, batches, options);
        var first = byId.LoadAsync(1, ct);
        await batches.DispatchAsync();
        await first;

        // act
        var byName = new OrganizationByNameDataLoader(store, batches, options);
        var result = byName.LoadAsync(["org-1", "org-2", "org-3"], ct);
        await batches.DispatchAsync();

        // assert
        Assert.Equal([1, 2, 3], (await result).Select(o => o!.Id));
        Assert.Collection(store.NameBatches, keys => Assert.Equal(["org-2", "org-3"], keys));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadAsync_Should_PreserveBatchKeys_When_AlternateLookupWasEvicted(
        bool useKeyValuePairLookups)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore { UseKeyValuePairLookups = useKeyValuePairLookups };
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        var cache = new PromiseCache(10);
        var options = new DataLoaderOptions { Cache = cache, MaxBatchSize = 2 };
        var byId = new OrganizationByIdDataLoader(store, batches, options);
        var byName = new OrganizationByNameDataLoader(store, batches, options);
        var first = scheduler.Run(() => byId.LoadAsync(1, ct));
        await batches.DispatchAsync();
        await first;
        scheduler.RunPending();

        // Touch the ID at 90% capacity, then evict the alternate name.
        for (var i = 0; i < 7; i++)
        {
            cache.TryAdd(new PromiseCacheKey("other", i), Promise<int>.Create(i));
        }

        await scheduler.Run(() => byId.LoadAsync(1, ct));
        scheduler.RunPending();
        for (var i = 7; i < 9; i++)
        {
            cache.TryAdd(new PromiseCacheKey("other", i), Promise<int>.Create(i));
        }

        // act
        await scheduler.Run(() => byId.LoadAsync(1, ct));
        scheduler.RunPending();
        var result = byName.LoadAsync(["org-1", "org-2", "org-3"], ct);
        await batches.DispatchAsync();

        // assert
        Assert.Equal([1, 2, 3], (await result).Select(o => o!.Id));
        Assert.Collection(store.NameBatches, keys => Assert.Equal(["org-2", "org-3"], keys));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadAsync_Should_RespectMaxBatchSize_When_RequestsMixHitsAndMisses(
        bool useCollection)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore();
        var batches = new ManualBatchScheduler();
        var options = new DataLoaderOptions { Cache = new PromiseCache(10), MaxBatchSize = 2 };
        var byName = new OrganizationByNameDataLoader(store, batches, options);
        byName.SetCacheEntry("org-1", Task.FromResult(store.FindById(1)));
        string[] names = ["org-2", "org-1", "org-3", "org-2", "org-4", "org-5", "org-6"];

        // act
        var result = LoadAsync();
        await batches.DispatchAsync();

        // assert
        Assert.Equal([2, 1, 3, 2, 4, 5, 6], (await result).Select(o => o!.Id));
        Assert.Collection(
            store.NameBatches,
            keys => Assert.Equal(["org-2", "org-3"], keys),
            keys => Assert.Equal(["org-4", "org-5"], keys),
            keys => Assert.Equal(["org-6"], keys));

        async Task<IReadOnlyList<Organization?>> LoadAsync()
        {
            if (useCollection)
            {
                return await byName.LoadAsync(names, ct);
            }

            return await Task.WhenAll(names.Select(name => byName.LoadAsync(name, ct)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Subscribe_Should_SkipNotFoundResult_When_ByIdCachedNullBeforeByNameIsCreated(
        bool useKeyValuePairLookups)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore { UseKeyValuePairLookups = useKeyValuePairLookups };
        var options = new DataLoaderOptions { Cache = new PromiseCache(100) };
        var byId = new OrganizationByIdDataLoader(store, AutoBatchScheduler.Default, options);
        await byId.LoadAsync(0, ct);

        // act
        var byName = new OrganizationByNameDataLoader(store, AutoBatchScheduler.Default, options);
        var organization = await byName.LoadAsync("org-1", ct);
        var missing = await byId.LoadAsync(0, ct);

        // assert
        Assert.Equal(new Organization(1, "org-1", 1), organization);
        Assert.Null(missing);
        Assert.Equal(2, store.FetchCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Subscribe_Should_SkipNotFoundResult_When_ByNameCachedNullBeforeByIdIsCreated(
        bool useKeyValuePairLookups)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore { UseKeyValuePairLookups = useKeyValuePairLookups };
        var options = new DataLoaderOptions { Cache = new PromiseCache(100) };
        var byName = new OrganizationByNameDataLoader(store, AutoBatchScheduler.Default, options);
        await byName.LoadAsync("unknown", ct);

        // act
        var byId = new OrganizationByIdDataLoader(store, AutoBatchScheduler.Default, options);
        var organization = await byId.LoadAsync(1, ct);
        var missing = await byName.LoadAsync("unknown", ct);

        // assert
        Assert.Equal(new Organization(1, "org-1", 1), organization);
        Assert.Null(missing);
        Assert.Equal(2, store.FetchCount);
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

    private static void AddLookup<TKey>(
        DataLoaderBase<TKey, Organization> dataLoader,
        OrganizationStore store,
        Func<Organization, TKey> lookup)
        where TKey : notnull
    {
        if (store.UseKeyValuePairLookups)
        {
            PromiseCacheObserver
                .Create<TKey, Organization, Organization>(
                    organization =>
                    {
                        store.CountLookup();
                        return new KeyValuePair<TKey, Organization>(
                            lookup(organization),
                            organization);
                    },
                    dataLoader)
                .Accept(dataLoader);
        }
        else
        {
            PromiseCacheObserver
                .Create<TKey, Organization>(
                    organization =>
                    {
                        store.CountLookup();
                        return lookup(organization);
                    },
                    dataLoader)
                .Accept(dataLoader);
        }
    }

    private sealed record Organization(int Id, string Name, int Version);

    private sealed class OrganizationStore
    {
        private int _version = 1;
        private int _lookupCount;
        private int _fetchCount;

        public List<string[]> NameBatches { get; } = [];

        public bool UseKeyValuePairLookups { get; init; }

        public int Version
        {
            get => Volatile.Read(ref _version);
            set => Volatile.Write(ref _version, value);
        }

        public int LookupCount => Volatile.Read(ref _lookupCount);

        public int FetchCount => Volatile.Read(ref _fetchCount);

        public void CountLookup() => Interlocked.Increment(ref _lookupCount);

        public void CountFetch() => Interlocked.Increment(ref _fetchCount);

        public Organization? FindById(int id)
            => id > 0 ? new Organization(id, $"org-{id}", Version) : null;

        public Organization? FindByName(string name)
            => name.StartsWith("org-", StringComparison.Ordinal)
                ? FindById(int.Parse(name.AsSpan(4)))
                : null;
    }

    private sealed class OrganizationByIdDataLoader : DataLoaderBase<int, Organization>
    {
        private readonly OrganizationStore _store;

        public OrganizationByIdDataLoader(
            OrganizationStore store,
            IBatchScheduler batchScheduler,
            DataLoaderOptions options)
            : base(batchScheduler, options)
        {
            _store = store;
            AddLookup(this, store, organization => organization.Id);
        }

        protected internal override ValueTask FetchAsync(
            IReadOnlyList<int> keys,
            Memory<Result<Organization?>> results,
            DataLoaderFetchContext<Organization> context,
            CancellationToken cancellationToken)
        {
            for (var i = 0; i < keys.Count; i++)
            {
                _store.CountFetch();
                results.Span[i] = Result<Organization?>.Resolve(_store.FindById(keys[i]));
            }

            return default;
        }
    }

    private sealed class OrganizationByNameDataLoader : DataLoaderBase<string, Organization>
    {
        private readonly OrganizationStore _store;

        public OrganizationByNameDataLoader(
            OrganizationStore store,
            IBatchScheduler batchScheduler,
            DataLoaderOptions options)
            : base(batchScheduler, options)
        {
            _store = store;
            AddLookup(this, store, organization => organization.Name);
        }

        protected internal override ValueTask FetchAsync(
            IReadOnlyList<string> keys,
            Memory<Result<Organization?>> results,
            DataLoaderFetchContext<Organization> context,
            CancellationToken cancellationToken)
        {
            _store.NameBatches.Add(keys.ToArray());
            for (var i = 0; i < keys.Count; i++)
            {
                _store.CountFetch();
                results.Span[i] = Result<Organization?>.Resolve(_store.FindByName(keys[i]));
            }

            return default;
        }
    }
}
