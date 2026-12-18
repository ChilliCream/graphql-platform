using Microsoft.Extensions.DependencyInjection;

namespace GreenDonut;

public sealed class PromiseCacheObserverTests
{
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
        var pending = current.LoadAsync(1, ct);
        await batches.DispatchAsync();
        var result = await pending;

        // assert
        Assert.Same(firstCache, current.Cache);
        Assert.Equal(2, queued);
        Assert.Equal(new Organization(1, "org-1", 2), result);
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
        var pending = byName.LoadAsync(["org-1", "org-2", "org-3"], ct);
        await batches.DispatchAsync();
        var result = await pending;

        // assert
        Assert.Equal([1, 2, 3], result.Select(o => o!.Id));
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
        await EvictLookupAsync(cache, scheduler, () => byId.LoadAsync(1, ct));

        // act
        await scheduler.Run(() => byId.LoadAsync(1, ct));
        scheduler.RunPending();
        var pending = byName.LoadAsync(["org-1", "org-2", "org-3"], ct);
        await batches.DispatchAsync();
        var result = await pending;

        // assert
        Assert.Equal([1, 2, 3], result.Select(o => o!.Id));
        Assert.Collection(store.NameBatches, keys => Assert.Equal(["org-2", "org-3"], keys));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadAsync_Should_ReuseTransformedValue_When_ValueTypeIsUnchanged(bool late)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        var cache = new PromiseCache(10);
        var options = new DataLoaderOptions { Cache = cache, MaxBatchSize = 2 };
        var children = new DataLoader<int, string>((_, _, _) => default, batches, options);
        var lengths = CreateLengthLoader(batches, options, out var fetched);
        using var toChild = PromiseCacheObserver.Create<int, string, string>(
            value => value == "parent" ? new(1, "child") : null,
            children);
        using var toLength = PromiseCacheObserver.Create<string, int, string>(
            value => value == "child" ? new(value, value.Length) : null,
            lengths);
        toChild.Accept(children);
        if (!late)
        {
            toLength.Accept(lengths);
        }

        scheduler.Run(() => cache.TryAdd(
            new PromiseCacheKey("source", 1),
            new Promise<string>("parent")));
        scheduler.RunPending();
        scheduler.RunPending();
        if (late)
        {
            toLength.Accept(lengths);
        }

        // act
        var pending = lengths.LoadAsync(["child", "ab", "abc"], ct);
        await batches.DispatchAsync();
        var result = await pending;

        // assert
        Assert.Equal([5, 2, 3], result);
        Assert.Collection(fetched, keys => Assert.Equal(["ab", "abc"], keys));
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
        var pendingName = names.LoadAsync(1, ct);
        var pendingLength = lengths.LoadAsync("org-1", ct);
        await batches.DispatchAsync();
        var name = await pendingName;
        var length = await pendingLength;

        // assert
        Assert.Equal("org-1", name);
        Assert.Equal(5, length);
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
    public async Task LoadAsync_Should_RestoreLookup_When_LookupWasRemoved()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        var options = new DataLoaderOptions { Cache = new PromiseCache(10), MaxBatchSize = 2 };
        var lengths = CreateLengthLoader(batches, options, out var fetched);
        var children = CreateChildLoader(batches, options);
        using var toLength = PromiseCacheObserver.Create<string, int, string>(
            value => new(value, value.Length),
            lengths);
        toLength.Accept(lengths);
        var first = scheduler.Run(() => children.LoadAsync(1, ct));
        await batches.DispatchAsync();
        await first;
        scheduler.RunPending();
        lengths.RemoveCacheEntry("child");

        // act
        await scheduler.Run(() => children.LoadAsync(1, ct));
        scheduler.RunPending();
        var pending = lengths.LoadAsync(["child", "ab", "abc"], ct);
        await batches.DispatchAsync();
        var result = await pending;

        // assert
        Assert.Equal([5, 2, 3], result);
        Assert.Collection(fetched, keys => Assert.Equal(["ab", "abc"], keys));
    }

    [Fact]
    public async Task LoadAsync_Should_RestoreLookup_When_LookupWasLoadedBeforeSource()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        var cache = new PromiseCache(10);
        var options = new DataLoaderOptions { Cache = cache, MaxBatchSize = 2 };
        var lengths = CreateLengthLoader(batches, options, out var fetched);
        var children = CreateChildLoader(batches, options);
        using var toLength = PromiseCacheObserver.Create<string, int, string>(
            value => new(value, value.Length),
            lengths);
        toLength.Accept(lengths);
        var direct = scheduler.Run(() => lengths.LoadAsync("child", ct));
        await batches.DispatchAsync();
        await direct;
        fetched.Clear();
        var first = scheduler.Run(() => children.LoadAsync(1, ct));
        await batches.DispatchAsync();
        await first;
        scheduler.RunPending();
        await EvictLookupAsync(cache, scheduler, () => children.LoadAsync(1, ct));

        // act
        await scheduler.Run(() => children.LoadAsync(1, ct));
        scheduler.RunPending();
        var pending = lengths.LoadAsync(["child", "ab", "abc"], ct);
        await batches.DispatchAsync();
        var result = await pending;

        // assert
        Assert.Equal([5, 2, 3], result);
        Assert.Collection(fetched, keys => Assert.Equal(["ab", "abc"], keys));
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

    private static async Task EvictLookupAsync(
        PromiseCache cache,
        DeferredTaskScheduler scheduler,
        Func<Task> loadSource)
    {
        for (var i = 0; i < 7; i++)
        {
            cache.TryAdd(new PromiseCacheKey("other", i), Promise<int>.Create(i));
        }

        await scheduler.Run(loadSource);
        scheduler.RunPending();
        for (var i = 7; i < 9; i++)
        {
            cache.TryAdd(new PromiseCacheKey("other", i), Promise<int>.Create(i));
        }
    }

    private static DataLoader<int, string> CreateChildLoader(
        IBatchScheduler scheduler,
        DataLoaderOptions options)
        => new(
            (_, results, _) =>
            {
                results.Span[0] = Result<string?>.Resolve("child");
                return default;
            },
            scheduler,
            options);

    private static DataLoader<string, int> CreateLengthLoader(
        IBatchScheduler scheduler,
        DataLoaderOptions options,
        out List<string[]> fetched)
    {
        var log = fetched = [];
        return new DataLoader<string, int>(
            (keys, results, _) =>
            {
                log.Add(keys.ToArray());
                for (var i = 0; i < keys.Count; i++)
                {
                    results.Span[i] = Result<int>.Resolve(keys[i].Length);
                }

                return default;
            },
            scheduler,
            options);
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
