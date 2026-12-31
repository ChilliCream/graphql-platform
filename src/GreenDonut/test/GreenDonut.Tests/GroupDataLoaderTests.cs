namespace GreenDonut;

public sealed class GroupDataLoaderTests
{
    [Fact]
    public async Task LoadSingleAsync()
    {
        // arrange
        var dataLoader = new CustomBatchDataLoader(
            new AutoBatchScheduler(),
            new DataLoaderOptions());

        // act
        var result = await dataLoader.LoadRequiredAsync("abc", TestContext.Current.CancellationToken);

        // assert
        var value = Assert.Single(result);
        Assert.Equal("Value:abc", value);
    }

    [Fact]
    public async Task LoadTwoAsync()
    {
        // arrange
        var dataLoader = new CustomBatchDataLoader(
            new DelayDispatcher(),
            new DataLoaderOptions());

        // act
        var result1 = dataLoader.LoadRequiredAsync("1abc", TestContext.Current.CancellationToken);
        var result2 = dataLoader.LoadRequiredAsync("0abc", TestContext.Current.CancellationToken);

        // assert
        var value1 = Assert.Single(await result1);
        Assert.Equal("Value:1abc", value1);
        var value2 = Assert.Single(await result2);
        Assert.Equal("Value:0abc", value2);
    }

    public class CustomBatchDataLoader : GroupedDataLoader<string, string>
    {
        public CustomBatchDataLoader(
            IBatchScheduler batchScheduler,
            DataLoaderOptions options)
            : base(batchScheduler, options)
        {
        }

        protected override Task<ILookup<string, string>> LoadGroupedBatchAsync(
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken)
            => Task.FromResult(keys.ToLookup(t => t, t => "Value:" + t));
    }
}
