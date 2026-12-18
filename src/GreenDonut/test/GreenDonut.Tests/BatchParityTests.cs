namespace GreenDonut;

public sealed class BatchParityTests
{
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
        var lengths = CreateLoader(batches, options, out var fetched);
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

        scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("source", 1), new Promise<string>("parent")));
        scheduler.RunPending();
        scheduler.RunPending();
        if (late)
        {
            toLength.Accept(lengths);
        }

        // act
        var result = lengths.LoadAsync(["child", "ab", "abc"], ct);
        await batches.DispatchAsync();

        // assert
        Assert.Equal([5, 2, 3], await result);
        Assert.Collection(fetched, keys => Assert.Equal(["ab", "abc"], keys));
    }

    [Theory]
    [InlineData("collision")]
    [InlineData("custom")]
    [InlineData("eviction")]
    [InlineData("removed")]
    public async Task LoadAsync_Should_PreserveBatches_When_AlternateKeyIsLost(string scenario)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var scheduler = new DeferredTaskScheduler();
        var batches = new ManualBatchScheduler();
        var cache = new PromiseCache(10);
        var options = new DataLoaderOptions { Cache = cache, MaxBatchSize = 2 };
        var lengths = CreateLoader(batches, options, out var fetched);
        var names = new DataLoader<int, string>(
            (_, results, _) =>
            {
                results.Span[0] = Result<string?>.Resolve("child");
                return default;
            },
            batches,
            options);
        using var byName = PromiseCacheObserver.Create<string, int, string>(
            value => new(value, value.Length),
            lengths);
        using var observer = scenario == "custom"
            ? cache.Subscribe<string>(
                (view, value) => view.TryAdd(
                    new PromiseCacheKey(lengths.CacheKeyType, value.Task.Result),
                    new Promise<int>(value.Task.Result.Length)),
                lengths.CacheKeyType)
            : null;
        if (observer is null)
        {
            byName.Accept(lengths);
        }

        if (scenario == "collision")
        {
            var direct = scheduler.Run(() => lengths.LoadAsync("child", ct));
            await batches.DispatchAsync();
            await direct;
            fetched.Clear();
        }

        var first = scheduler.Run(() => names.LoadAsync(1, ct));
        await batches.DispatchAsync();
        await first;
        scheduler.RunPending();
        if (scenario == "removed")
        {
            lengths.RemoveCacheEntry("child");
        }
        else
        {
            Fill(cache, 0, 7);
            await scheduler.Run(() => names.LoadAsync(1, ct));
            scheduler.RunPending();
            Fill(cache, 7, 9);
        }

        // act
        await scheduler.Run(() => names.LoadAsync(1, ct));
        scheduler.RunPending();
        var result = lengths.LoadAsync(["child", "ab", "abc"], ct);
        await batches.DispatchAsync();

        // assert
        Assert.Equal([5, 2, 3], await result);
        Assert.Collection(fetched, keys => Assert.Equal(["ab", "abc"], keys));
    }

    [Fact]
    public async Task LoadAsync_Should_ReuseInterceptedValue_When_CapacityIsExceeded()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var batches = new ManualBatchScheduler();
        var cache = new PromiseCache(10) { Interceptor = new PassThrough() };
        var options = new DataLoaderOptions { Cache = cache, MaxBatchSize = 2 };
        var loader = CreateLoader(batches, options, out var fetched);
        var first = loader.LoadAsync("child", ct);
        await batches.DispatchAsync();
        await first;
        fetched.Clear();
        Fill(cache, 0, 10);

        // act
        var result = loader.LoadAsync(["child", "ab", "abc"], ct);
        await batches.DispatchAsync();

        // assert
        Assert.Equal([5, 2, 3], await result);
        Assert.Collection(fetched, keys => Assert.Equal(["ab", "abc"], keys));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(7, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(7, true)]
    public async Task LoadAsync_Should_KeepExactBatchKeys_When_LoadingInWaves(int max, bool bulk)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var batches = new ManualBatchScheduler();
        var options = new DataLoaderOptions { Cache = new PromiseCache(512), MaxBatchSize = max };
        var loader = CreateLoader(batches, options, out var fetched);
        var random = new Random(42);
        var seen = new HashSet<string>();
        var expected = new List<string[]>();
        var actual = new List<int>();
        var results = new List<int>();
        for (var i = 0; i < 60; i += 3)
        {
            var key = $"id-{i}";
            seen.Add(key);
            loader.SetCacheEntry(key, Task.FromResult(key.Length));
        }

        // act
        for (var wave = 0; wave < 12; wave++)
        {
            var keys = Enumerable.Range(0, 80).Select(_ => $"id-{random.Next(240)}").ToArray();
            results.AddRange(keys.Select(k => k.Length));
            expected.AddRange(keys.Where(seen.Add).Chunk(max == 0 ? keys.Length : max));
            if (bulk)
            {
                var pending = loader.LoadAsync(keys, ct);
                await batches.DispatchAsync();
                actual.AddRange(await pending);
            }
            else
            {
                var pending = Task.WhenAll(keys.Select(k => loader.LoadAsync(k, ct)));
                await batches.DispatchAsync();
                foreach (var item in await pending)
                {
                    actual.Add(item);
                }
            }
        }

        // assert
        Assert.Equal(results, actual);
        Assert.Equal(expected, fetched);
    }

    private static DataLoader<string, int> CreateLoader(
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

    private static void Fill(PromiseCache cache, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            cache.TryAdd(new PromiseCacheKey("other", i), Promise<int>.Create(i));
        }
    }

    private sealed class PassThrough : IPromiseCacheInterceptor
    {
        public Promise<T> GetOrAddPromise<T>(
            PromiseCacheKey key,
            Func<PromiseCacheKey, Promise<T>> createPromise)
            => createPromise(key);

        public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise) => false;
    }
}
