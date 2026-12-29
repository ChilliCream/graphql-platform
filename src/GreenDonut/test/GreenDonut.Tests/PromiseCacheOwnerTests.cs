namespace GreenDonut;

public sealed class PromiseCacheOwnerTests
{
    [Fact]
    public void Cache_Should_BeNew_When_PreviousOwnerIsDisposed()
    {
        // arrange
        var pool = PromiseCachePool.Create();
        var previous = new PromiseCacheOwner(pool);
        previous.Dispose();

        // act
        using var current = new PromiseCacheOwner(pool);

        // assert
        Assert.NotSame(previous.Cache, current.Cache);
    }

    [Fact]
    public void Dispose_Should_CancelTask_When_TaskIsPending()
    {
        // arrange
        var owner = new PromiseCacheOwner(PromiseCachePool.Create());
        var task = owner.Cache.GetOrAddTask(
            new PromiseCacheKey("Value", 1),
            _ => Promise<string>.Create());

        // act
        owner.Dispose();

        // assert
        Assert.True(task.IsCanceled);
    }

    [Fact]
    public void EnsureNewCachesAreIssued()
    {
        // arrange
        var pool = PromiseCachePool.Create();

        // act
        using var cacheOwner1 = new PromiseCacheOwner(pool);
        using var cacheOwner2 = new PromiseCacheOwner(pool);

        // assert
        Assert.NotSame(cacheOwner1.Cache, cacheOwner2.Cache);
    }

    [Fact]
    public void DisposingTwoTimesWillNotThrow()
    {
        var cacheOwner = new PromiseCacheOwner();
        cacheOwner.Dispose();
        cacheOwner.Dispose();
    }
}
