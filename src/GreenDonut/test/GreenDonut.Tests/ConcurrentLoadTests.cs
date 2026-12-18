namespace GreenDonut;

public sealed class ConcurrentLoadTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(7, 37)]
    [InlineData(32, 8)]
    public async Task LoadAsync_Should_FetchEveryKeyOnce_When_CallersOverlap(int max, int expected)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var batches = new ManualBatchScheduler();
        var options = new DataLoaderOptions { Cache = new PromiseCache(512), MaxBatchSize = max };
        var fetched = new List<int[]>();
        var loader = new DataLoader<int, int>(
            (keys, results, _) =>
            {
                fetched.Add(keys.ToArray());
                for (var i = 0; i < keys.Count; i++)
                {
                    results.Span[i] = Result<int>.Resolve(keys[i]);
                }

                return default;
            },
            batches,
            options);
        var pending = new Task<int>[2048];

        // act
        Parallel.For(0, pending.Length, i => pending[i] = loader.LoadAsync(i % 256, ct));
        await batches.DispatchAsync();
        var values = await Task.WhenAll(pending);

        // assert
        Assert.Equal(Enumerable.Range(0, pending.Length).Select(i => i % 256), values);
        Assert.Equal(expected, fetched.Count);
        Assert.Equal(Enumerable.Range(0, 256), fetched.SelectMany(batch => batch).Order());
    }

    [Fact]
    public async Task Subscribe_Should_DeliverOncePerSubscriber_When_CompletionRacesWithReplay()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var counts = new int[512, 4];
        var notifications = new List<Task>();
        var scheduler = new DeferredTaskScheduler();

        // act
        for (var i = 0; i < counts.GetLength(0); i++)
        {
            var cache = new PromiseCache(10);
            var promise = Promise<int>.Create();
            scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("source", i), promise));
            var row = i;
            var pending = new TaskCompletionSource[4];
            for (var j = 0; j < pending.Length; j++)
            {
                pending[j] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                notifications.Add(pending[j].Task);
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
                        pending[column].TrySetResult();
                    },
                    null);
            }
        }

        scheduler.RunPending();
        await Task.WhenAll(notifications).WaitAsync(TimeSpan.FromSeconds(10), ct);

        // assert
        Assert.Equal(Enumerable.Repeat(1, counts.Length), counts.Cast<int>());
    }
}
