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
        scheduler.Run(
            () => cache.TryAdd(new PromiseCacheKey("a", 1), new Promise<string>("stale")));
        cache.Clear();

        var observed = new List<string>();
        using var subscription = cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);
        scheduler.Run(
            () => cache.TryAdd(new PromiseCacheKey("a", 2), new Promise<string>("fresh")));

        // act
        scheduler.RunPending();

        // assert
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
    public async Task LoadAsync_Should_FetchCurrentValue_When_PreviousOwnerNotifiesAfterCacheIsReused()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore();
        var pool = PromiseCachePool.Create(cacheSize: 100, maximumRetained: 1);
        var scheduler = new DeferredTaskScheduler();

        // the first owner loads through both DataLoaders; the cache notifications stay queued
        var firstOwner = new PromiseCacheOwner(pool);
        var firstCache = firstOwner.Cache;
        var firstOptions = new DataLoaderOptions { Cache = firstCache };
        var firstById = new OrganizationByIdDataLoader(
            store,
            AutoBatchScheduler.Default,
            firstOptions);
        var firstByName = new OrganizationByNameDataLoader(
            store,
            AutoBatchScheduler.Default,
            firstOptions);
        var (byIdTask, byNameTask) = scheduler.Run(
            () => (firstById.LoadAsync(1, ct), firstByName.LoadAsync("org-1", ct)));
        await byIdTask;
        await byNameTask;
        firstOwner.Dispose();

        store.Version = 2;

        using var secondOwner = new PromiseCacheOwner(pool);
        var secondOptions = new DataLoaderOptions { Cache = secondOwner.Cache };
        var secondById = new OrganizationByIdDataLoader(
            store,
            AutoBatchScheduler.Default,
            secondOptions);
        scheduler.RunPending();

        // act
        var organization = await secondById.LoadAsync(1, ct);

        // assert
        Assert.Same(firstCache, secondOwner.Cache);
        Assert.Equal(new Organization(1, "org-1", 2), organization);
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
        await using var services = new ServiceCollection()
            .AddSingleton(store)
            .AddSingleton(PromiseCachePool.Create(cacheSize: 100, maximumRetained: 1))
            .AddDataLoader<OrganizationByIdDataLoader>()
            .AddDataLoader<OrganizationByNameDataLoader>()
            .BuildServiceProvider();
        var staleResults = 0;

        // act
        for (var i = 0; i < 500; i++)
        {
            using (var scope = services.CreateScope())
            {
                var byId = scope.ServiceProvider
                    .GetRequiredService<OrganizationByIdDataLoader>();
                var byName = scope.ServiceProvider
                    .GetRequiredService<OrganizationByNameDataLoader>();
                await byId.LoadAsync(1, ct);
                await byName.LoadAsync("org-1", ct);
            }

            store.Version++;

            using (var scope = services.CreateScope())
            {
                var byId = scope.ServiceProvider.GetRequiredService<OrganizationByIdDataLoader>();
                var organization = await byId.LoadAsync(1, ct);

                if (organization?.Version != store.Version)
                {
                    staleResults++;
                }
            }
        }

        // assert
        Assert.Equal(0, staleResults);
    }

    [Fact]
    public async Task LoadAsync_Should_StopNotifyingObservers_When_KeyValuePairLookupsObserveEachOther()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new OrganizationStore { UseKeyValuePairLookups = true };
        var scheduler = new DeferredTaskScheduler();
        var options = new DataLoaderOptions { Cache = new PromiseCache(100) };
        var byId = new OrganizationByIdDataLoader(store, AutoBatchScheduler.Default, options);
        var byName = new OrganizationByNameDataLoader(store, AutoBatchScheduler.Default, options);
        var (byIdTask, byNameTask) = scheduler.Run(
            () => (byId.LoadAsync(1, ct), byName.LoadAsync("org-1", ct)));
        await byIdTask;
        await byNameTask;

        // act
        var rounds = 0;

        while (rounds < 100 && scheduler.RunPending() > 0)
        {
            rounds++;
        }

        // assert
        Assert.Equal(0, scheduler.PendingCount);
        Assert.Equal(2, store.LookupCount);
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
            for (var i = 0; i < keys.Count; i++)
            {
                _store.CountFetch();
                results.Span[i] = Result<Organization?>.Resolve(_store.FindByName(keys[i]));
            }

            return default;
        }
    }
}
