namespace GreenDonut;

public sealed class NotificationParityTests
{
    [Fact]
    public async Task Clear_Should_LeaveSharedTaskRunning_When_SecondLevelCacheOwnsPromise()
    {
        // arrange
        var interceptor = new SharedCache();
        var first = new PromiseCache(10) { Interceptor = interceptor };
        var second = new PromiseCache(10) { Interceptor = interceptor };
        var key = new PromiseCacheKey("source", 1);
        var original = first.GetOrAddTask(key, _ => Promise<string>.Create());
        var shared = second.GetOrAddTask(key, _ => Promise<string>.Create());

        // act
        first.Clear();
        ((Promise<string>)interceptor.Value!).TrySetResult("shared");

        // assert
        Assert.Same(original, shared);
        Assert.False(shared.IsCanceled);
        Assert.Equal("shared", await shared);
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

        scheduler.Run(() => cache.TryAdd(new PromiseCacheKey("source", 1), promise));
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

    private sealed class SharedCache : IPromiseCacheInterceptor
    {
        public IPromise? Value { get; private set; }

        public Promise<T> GetOrAddPromise<T>(
            PromiseCacheKey key,
            Func<PromiseCacheKey, Promise<T>> createPromise)
            => (Promise<T>)(Value ??= createPromise(key));

        public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise) => false;
    }
}
