namespace GreenDonut;

public sealed class PromiseCacheOwnerTests
{
    [Fact]
    public void Cache_Should_BeNew_When_PreviousOwnerIsDisposed()
    {
        // arrange
        var previous = new PromiseCacheOwner();
        previous.Dispose();

        // act
        using var current = new PromiseCacheOwner();

        // assert
        Assert.NotSame(previous.Cache, current.Cache);
    }

    [Fact]
    public void Cache_Should_HaveDefaultSize_When_NoSizeIsGiven()
    {
        // arrange & act
        using var owner = new PromiseCacheOwner();

        // assert
        Assert.Equal(100_000, owner.Cache.Size);
    }

    [Fact]
    public void Cache_Should_HaveGivenSize_When_SizeIsGiven()
    {
        // arrange & act
        using var owner = new PromiseCacheOwner(cacheSize: 500);

        // assert
        Assert.Equal(500, owner.Cache.Size);
    }

    [Fact]
    public async Task Dispose_Should_CancelOnlyPendingTasks_When_CacheHasCompletedTasks()
    {
        // arrange
        var owner = new PromiseCacheOwner();
        var firstPending = owner.Cache.GetOrAddTask(CreateKey(1), _ => Promise<string>.Create());
        var completed = owner.Cache.GetOrAddTask(CreateKey(2), _ => new Promise<string>("value"));
        var lastPending = owner.Cache.GetOrAddTask(CreateKey(3), _ => Promise<string>.Create());

        // act
        owner.Dispose();

        // assert
        Assert.True(firstPending.IsCanceled);
        Assert.Equal("value", await completed);
        Assert.True(lastPending.IsCanceled);
    }

    [Fact]
    public void DisposingTwoTimesWillNotThrow()
    {
        var cacheOwner = new PromiseCacheOwner();
        cacheOwner.Dispose();
        cacheOwner.Dispose();
    }

    [Fact]
    public async Task GetOrAddTask_Should_SkipInterceptor_When_OwnerIsDisposed()
    {
        // arrange
        var interceptor = new CountingInterceptor();
        var owner = new PromiseCacheOwner(interceptor);
        await owner.Cache.GetOrAddTask(CreateKey(1), _ => new Promise<string>("value"));

        // act
        owner.Dispose();
        await owner.Cache.GetOrAddTask(CreateKey(2), _ => new Promise<string>("value"));

        // assert
        Assert.Equal(1, interceptor.Count);
    }

    [Fact]
    public void Publish_Should_NotNotifySubscriber_When_OwnerIsDisposed()
    {
        // arrange
        var owner = new PromiseCacheOwner();
        var observed = new List<string>();
        owner.Cache.Subscribe<string>(
            (_, promise) => observed.Add(promise.Task.Result),
            skipCacheKeyType: null);
        owner.Cache.Publish("before");

        // act
        owner.Dispose();
        owner.Cache.Publish("after");

        // assert
        Assert.Equal(["before"], observed);
    }

    private static PromiseCacheKey CreateKey(int key) => new("Value", key);

    private sealed class CountingInterceptor : IPromiseCacheInterceptor
    {
        public int Count { get; private set; }

        public Promise<T> GetOrAddPromise<T>(
            PromiseCacheKey key,
            Func<PromiseCacheKey, Promise<T>> createPromise)
        {
            Count++;
            return createPromise(key);
        }

        public bool TryAdd<T>(PromiseCacheKey key, Promise<T> promise) => false;
    }
}
