namespace HotChocolate.CostAnalysis;

public sealed class VariableValueCostCacheTests
{
    [Fact]
    public void SetCost_Should_AllocateNothing_When_OneCostIsStored()
    {
        // arrange
        // Warm up before measuring allocations.
        var warmUp = new VariableValueCostCache();
        warmUp.SetCost("a", "F", cost: 1.0);
        _ = warmUp.TryGetCost("a", "F", out _);
        var cache = new VariableValueCostCache();

        // act
        var before = GC.GetAllocatedBytesForCurrentThread();
        cache.SetCost("a", "F", cost: 4.0);
        var found = cache.TryGetCost("a", "F", out var cost);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // assert
        Assert.True(found);
        Assert.Equal(4.0, cost);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void TryGetCost_Should_ReturnEachCost_When_SeveralKeysAreStored()
    {
        // arrange
        var cache = new VariableValueCostCache();
        cache.SetCost("a", "F", cost: 1.0);
        cache.SetCost("a", "G", cost: 2.0);
        cache.SetCost("b", "F", cost: 3.0);

        // act
        _ = cache.TryGetCost("a", "F", out var first);
        _ = cache.TryGetCost("a", "G", out var second);
        _ = cache.TryGetCost("b", "F", out var third);
        var foundUnstoredKey = cache.TryGetCost("b", "G", out _);

        // assert
        Assert.Equal(1.0, first);
        Assert.Equal(2.0, second);
        Assert.Equal(3.0, third);
        Assert.False(foundUnstoredKey);
    }
}
