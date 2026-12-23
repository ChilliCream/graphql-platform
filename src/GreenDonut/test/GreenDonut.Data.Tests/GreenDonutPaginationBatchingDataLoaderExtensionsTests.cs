using System.Collections.Concurrent;

namespace GreenDonut.Data;

public sealed class GreenDonutPaginationBatchingDataLoaderExtensionsTests
{
    [Fact]
    public void With_Should_ReturnSameBranch_When_PagingArgumentsAreEqual()
    {
        // arrange
        var loader = new PageDataLoader();
        var arguments = new PagingArguments(first: 10, after: "abc", includeTotalCount: true)
        {
            EnableRelativeCursors = true
        };

        // act
        var firstBranch = loader.With(arguments);
        var secondBranch = loader.With(arguments);

        // assert
        Assert.Same(firstBranch, secondBranch);
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(null, true, false)]
    [InlineData(10, false, true)]
    [InlineData(10, true, false)]
    public async Task With_Should_ReturnSeparateBranches_When_OnlyIncludeTotalCountDiffers(
        int? first,
        bool firstIncludesTotalCount,
        bool secondIncludesTotalCount)
    {
        // arrange
        var loader = new PageDataLoader();

        // act
        var firstBranch = loader.With(new PagingArguments(first, includeTotalCount: firstIncludesTotalCount));
        var secondBranch = loader.With(new PagingArguments(first, includeTotalCount: secondIncludesTotalCount));
        var firstPage = await firstBranch.LoadAsync(1, TestContext.Current.CancellationToken);
        var secondPage = await secondBranch.LoadAsync(1, TestContext.Current.CancellationToken);

        // assert
        Assert.NotSame(firstBranch, secondBranch);
        Assert.Equal(firstIncludesTotalCount, firstPage!.TotalCount.HasValue);
        Assert.Equal(secondIncludesTotalCount, secondPage!.TotalCount.HasValue);
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(null, true, false)]
    [InlineData(10, false, true)]
    [InlineData(10, true, false)]
    public async Task With_Should_ReturnSeparateBranches_When_OnlyEnableRelativeCursorsDiffers(
        int? first,
        bool firstEnablesRelativeCursors,
        bool secondEnablesRelativeCursors)
    {
        // arrange
        var loader = new PageDataLoader();
        var firstArguments = new PagingArguments(first) { EnableRelativeCursors = firstEnablesRelativeCursors };
        var secondArguments = new PagingArguments(first) { EnableRelativeCursors = secondEnablesRelativeCursors };

        // act
        var firstBranch = loader.With(firstArguments);
        var secondBranch = loader.With(secondArguments);
        await firstBranch.LoadAsync(1, TestContext.Current.CancellationToken);
        await secondBranch.LoadAsync(1, TestContext.Current.CancellationToken);

        // assert
        Assert.NotSame(firstBranch, secondBranch);
        Assert.Collection(
            loader.FetchedWith,
            arguments => Assert.Equal(firstArguments, arguments),
            arguments => Assert.Equal(secondArguments, arguments));
    }

    private sealed class PageDataLoader()
        : StatefulBatchDataLoader<int, Page<string>>(AutoBatchScheduler.Default, new DataLoaderOptions())
    {
        public ConcurrentQueue<PagingArguments> FetchedWith { get; } = new();

        protected override Task<IReadOnlyDictionary<int, Page<string>>> LoadBatchAsync(
            IReadOnlyList<int> keys,
            DataLoaderFetchContext<Page<string>> context,
            CancellationToken cancellationToken)
        {
            var arguments = context.GetPagingArguments();
            FetchedWith.Enqueue(arguments);

            IReadOnlyDictionary<int, Page<string>> pages = keys.ToDictionary(
                key => key,
                _ => Page<string>.Create(
                    items: ["a"],
                    hasNextPage: false,
                    hasPreviousPage: false,
                    createCursor: static item => item,
                    totalCount: arguments.IncludeTotalCount ? 1 : null));
            return Task.FromResult(pages);
        }
    }
}
