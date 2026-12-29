using CookieCrumble.Resources;
using Microsoft.EntityFrameworkCore;

namespace GreenDonut.Data;

[Collection(PostgresCacheCollectionFixture.DefinitionName)]
public class StringCursorPagingTests(PostgreSqlResource resource)
{
    private static readonly PagingArguments s_nullsLast = new() { NullOrdering = NullOrdering.NativeNullsLast };

    private static readonly (int ParentId, string? Title)[] s_longTitles =
    [
        (1, new string('a', 500)),
        (1, new string('a', 500)),
        (1, new string('é', 300)),
        (1, "Atlas review"),
        (1, null),
        (2, new string('界', 500)),
        (2, new string('界', 500)),
        (2, new string('a', 500)),
        (2, null),
        (2, string.Empty)
    ];

    private static readonly (int ParentId, string? Title)[] s_escapeTitles =
    [
        (1, @"Atlas review\"),
        (1, "Atlas review"),
        (1, "Atlas review"),
        (1, @"\null"),
        (1, @"\\null"),
        (1, "null"),
        (1, null),
        (1, string.Empty),
        (1, @"C:\temp\"),
        (1, "a:b"),
        (1, @"a\\:b"),
        (2, @"Atlas review\"),
        (2, @"\null"),
        (2, @"\\null"),
        (2, @"\\\null"),
        (2, null),
        (2, null),
        (2, string.Empty),
        (2, "a:"),
        (2, "b"),
        (2, ":")
    ];

    private string CreateConnectionString()
        => resource.GetConnectionString($"db_{Guid.NewGuid():N}");

    [Theory]
    [InlineData(TitleSet.Long)]
    [InlineData(TitleSet.Escapes)]
    [InlineData(TitleSet.Mixed)]
    public async Task ToPageAsync_Should_VisitEveryRowOnce_When_PagingForwardOneRowAtATime(TitleSet titles)
    {
        // arrange
        await using var context = await CreateContextAsync(titles);
        var expected = await GetOrderedIdsAsync(context);

        // act
        var traversal = await TraverseAsync(
            args => context.Sessions.OrderBy(t => t.Title).ThenBy(t => t.Id).ToPageAsync(args, TestToken),
            t => t.Id,
            forward: true,
            expected.Length);

        // assert
        Assert.Equal(expected, traversal.Ids);
        Assert.Equal(Flags(expected.Length, last: false), traversal.HasNextPage);
        Assert.Equal(Flags(expected.Length, last: true), traversal.HasPreviousPage);
        Assert.Equal((0, false), (traversal.PastEnd.Count, traversal.PastEnd.HasNextPage));
    }

    [Theory]
    [InlineData(TitleSet.Long)]
    [InlineData(TitleSet.Escapes)]
    [InlineData(TitleSet.Mixed)]
    public async Task ToPageAsync_Should_VisitEveryRowOnce_When_PagingBackwardOneRowAtATime(TitleSet titles)
    {
        // arrange
        await using var context = await CreateContextAsync(titles);
        var expected = Enumerable.Reverse(await GetOrderedIdsAsync(context)).ToArray();

        // act
        var traversal = await TraverseAsync(
            args => context.Sessions.OrderBy(t => t.Title).ThenBy(t => t.Id).ToPageAsync(args, TestToken),
            t => t.Id,
            forward: false,
            expected.Length);

        // assert
        Assert.Equal(expected, traversal.Ids);
        Assert.Equal(Flags(expected.Length, last: true), traversal.HasNextPage);
        Assert.Equal(Flags(expected.Length, last: false), traversal.HasPreviousPage);
        Assert.Equal((0, false), (traversal.PastEnd.Count, traversal.PastEnd.HasPreviousPage));
    }

    [Fact]
    public async Task ToPageAsync_Should_VisitEveryRowOnce_When_PagingDescending()
    {
        // arrange
        await using var context = await CreateContextAsync(TitleSet.Mixed);
        var expected = await context.Sessions
            .OrderByDescending(t => t.Title)
            .ThenByDescending(t => t.Id)
            .Select(t => t.Id)
            .ToArrayAsync(TestToken);

        // act
        var traversal = await TraverseAsync(
            args => context.Sessions
                .OrderByDescending(t => t.Title)
                .ThenByDescending(t => t.Id)
                .ToPageAsync(args, TestToken),
            t => t.Id,
            forward: true,
            expected.Length);

        // assert
        Assert.Equal(expected, traversal.Ids);
    }

    [Fact]
    public async Task ToPageAsync_Should_VisitEveryRowOnce_When_OnlyOrderColumnsAreProjected()
    {
        // arrange
        await using var context = await CreateContextAsync(TitleSet.Mixed);
        var expected = await GetOrderedIdsAsync(context);

        // act
        var traversal = await TraverseAsync(
            args => context.Sessions
                .Select(t => new SessionRow { Id = t.Id, Title = t.Title })
                .OrderBy(t => t.Title)
                .ThenBy(t => t.Id)
                .ToPageAsync(args, TestToken),
            t => t.Id,
            forward: true,
            expected.Length);

        // assert
        Assert.Equal(expected, traversal.Ids);
    }

    [Fact]
    public async Task ToPageAsync_Should_VisitEveryRowOnce_When_BucketPrecedesTitle()
    {
        // arrange
        await using var context = await CreateContextAsync(TitleSet.Mixed);
        var expected = await context.Sessions
            .OrderBy(t => t.Bucket)
            .ThenBy(t => t.Title)
            .ThenBy(t => t.Id)
            .Select(t => t.Id)
            .ToArrayAsync(TestToken);

        // act
        var traversal = await TraverseAsync(
            args => context.Sessions
                .OrderBy(t => t.Bucket)
                .ThenBy(t => t.Title)
                .ThenBy(t => t.Id)
                .ToPageAsync(args, TestToken),
            t => t.Id,
            forward: true,
            expected.Length);

        // assert
        Assert.Equal(expected, traversal.Ids);
    }

    [Theory]
    [InlineData(TitleSet.Long, 1, true)]
    [InlineData(TitleSet.Long, 2, false)]
    [InlineData(TitleSet.Escapes, 1, true)]
    [InlineData(TitleSet.Escapes, 2, false)]
    [InlineData(TitleSet.Mixed, 1, false)]
    [InlineData(TitleSet.Mixed, 2, true)]
    public async Task ToBatchPageAsync_Should_VisitEveryRowOnce_When_PagingOneRowAtATime(
        TitleSet titles,
        int parentId,
        bool forward)
    {
        // arrange
        await using var context = await CreateContextAsync(titles);
        var expected = await GetOrderedIdsAsync(context, parentId);

        if (!forward)
        {
            expected = Enumerable.Reverse(expected).ToArray();
        }

        // act
        var traversal = await TraverseAsync(
            async args =>
            {
                var pages = await context.Sessions
                    .OrderBy(t => t.Title)
                    .ThenBy(t => t.Id)
                    .ToBatchPageAsync(t => t.ParentId, args, TestToken);
                return pages[parentId];
            },
            t => t.Id,
            forward,
            expected.Length);

        // assert
        Assert.Equal(expected, traversal.Ids);
        Assert.Equal(Flags(expected.Length, last: false), forward ? traversal.HasNextPage : traversal.HasPreviousPage);
        Assert.Equal(0, traversal.PastEnd.Count);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task ToBatchPageAsync_Should_ReportTotalCount_When_PagingOneRowAtATime(int parentId, bool forward)
    {
        // arrange
        await using var context = await CreateContextAsync(TitleSet.Mixed);
        var expected = await GetOrderedIdsAsync(context, parentId);

        // act
        var traversal = await TraverseAsync(
            async args =>
            {
                var pages = await context.Sessions
                    .OrderBy(t => t.Title)
                    .ThenBy(t => t.Id)
                    .ToBatchPageAsync(t => t.ParentId, args with { IncludeTotalCount = true }, TestToken);
                return pages[parentId];
            },
            t => t.Id,
            forward,
            expected.Length);

        // assert
        Assert.Equal(expected.Length, traversal.TotalCounts.Distinct().Single());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToPageAsync_Should_JumpToTheRequestedPage_When_RelativeCursorsAreUsed(bool forward)
    {
        // arrange
        await using var context = await CreateContextAsync(TitleSet.Mixed);
        var expected = await GetOrderedIdsAsync(context);

        // act
        var jumps = await JumpAsync(
            args => context.Sessions.OrderBy(t => t.Title).ThenBy(t => t.Id).ToPageAsync(args, TestToken),
            expected,
            forward);

        // assert
        Assert.Equal(jumps.Expected, jumps.Actual);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task ToBatchPageAsync_Should_JumpToTheRequestedPage_When_RelativeCursorsAreUsed(
        int parentId,
        bool forward)
    {
        // arrange
        await using var context = await CreateContextAsync(TitleSet.Mixed);
        var expected = await GetOrderedIdsAsync(context, parentId);

        // act
        var jumps = await JumpAsync(
            async args =>
            {
                var pages = await context.Sessions
                    .OrderBy(t => t.Title)
                    .ThenBy(t => t.Id)
                    .ToBatchPageAsync(t => t.ParentId, args, TestToken);
                return pages[parentId];
            },
            expected,
            forward);

        // assert
        Assert.Equal(jumps.Expected, jumps.Actual);
    }

    private static CancellationToken TestToken => Xunit.TestContext.Current.CancellationToken;

    private static bool[] Flags(int count, bool last)
        => Enumerable.Range(0, count).Select(i => last ? i > 0 : i < count - 1).ToArray();

    private static async Task<int[]> GetOrderedIdsAsync(StringCursorContext context, int? parentId = null)
        => await context.Sessions
            .Where(t => parentId == null || t.ParentId == parentId)
            .OrderBy(t => t.Title)
            .ThenBy(t => t.Id)
            .Select(t => t.Id)
            .ToArrayAsync(TestToken);

    // Pages through the source one row at a time. The loop is capped so that a cursor which repeats
    // a row ends the test with a wrong id list instead of running forever.
    private static async Task<Traversal> TraverseAsync<T>(
        Func<PagingArguments, ValueTask<Page<T>>> fetch,
        Func<T, int> id,
        bool forward,
        int expectedRows)
    {
        var ids = new List<int>();
        var hasNextPage = new List<bool>();
        var hasPreviousPage = new List<bool>();
        var totalCounts = new List<int?>();
        string? cursor = null;
        Page<T> page;

        while (true)
        {
            page = await fetch(CreateArguments(forward, cursor));
            ids.Add(id(page.Single()));
            hasNextPage.Add(page.HasNextPage);
            hasPreviousPage.Add(page.HasPreviousPage);
            totalCounts.Add(page.TotalCount);

            if (!(forward ? page.HasNextPage : page.HasPreviousPage) || ids.Count > expectedRows)
            {
                break;
            }

            cursor = forward ? page.CreateEndCursor() : page.CreateStartCursor();
        }

        var lastCursor = forward ? page.CreateEndCursor() : page.CreateStartCursor();
        var pastEnd = await fetch(CreateArguments(forward, lastCursor));

        return new Traversal(
            [.. ids],
            [.. hasNextPage],
            [.. hasPreviousPage],
            [.. totalCounts],
            new PastEnd(pastEnd.Count, pastEnd.HasNextPage, pastEnd.HasPreviousPage));
    }

    // Requests every page that a relative cursor of the current page can reach, from every page.
    private static async Task<Jumps> JumpAsync<T>(
        Func<PagingArguments, ValueTask<Page<T>>> fetch,
        int[] orderedIds,
        bool forward)
        where T : SessionIdentity
    {
        var expected = new List<(int Page, int Id)>();
        var actual = new List<(int Page, int Id)>();
        var arguments = new PagingArguments
        {
            First = forward ? 1 : null,
            Last = forward ? null : 1,
            IncludeTotalCount = true,
            EnableRelativeCursors = true,
            NullOrdering = NullOrdering.NativeNullsLast
        };

        // The first requested page is the one at the other end of the data, so every jump has somewhere to go.
        var start = await fetch(arguments);

        for (var current = start; current.Count > 0;)
        {
            var cursors = forward
                ? current.CreateRelativeForwardCursors(maxCursors: 4)
                : current.CreateRelativeBackwardCursors(maxCursors: 4);

            foreach (var target in cursors)
            {
                var page = await fetch(
                    forward
                        ? arguments with { After = target.Cursor }
                        : arguments with { Before = target.Cursor });

                expected.Add((target.Page, orderedIds[target.Page - 1]));
                actual.Add((page.Index ?? -1, page.Single().Id));
            }

            if (cursors.IsEmpty)
            {
                break;
            }

            var next = forward ? cursors[0] : cursors[^1];
            current = await fetch(
                forward
                    ? arguments with { After = next.Cursor }
                    : arguments with { Before = next.Cursor });
        }

        return new Jumps([.. expected], [.. actual]);
    }

    private static PagingArguments CreateArguments(bool forward, string? cursor)
        => forward
            ? s_nullsLast with { First = 1, After = cursor }
            : s_nullsLast with { Last = 1, Before = cursor };

    private async Task<StringCursorContext> CreateContextAsync(TitleSet titleSet)
    {
        var context = new StringCursorContext(CreateConnectionString());
        await context.Database.EnsureCreatedAsync(TestToken);

        var titles = titleSet switch
        {
            TitleSet.Long => s_longTitles,
            TitleSet.Escapes => s_escapeTitles,
            _ => [.. s_longTitles, .. s_escapeTitles]
        };

        context.Sessions.AddRange(
            titles.Select(
                (t, i) => new Session
                {
                    Id = i + 1,
                    ParentId = t.ParentId,
                    Title = t.Title,
                    Bucket = t.Title is null ? 1 : 0
                }));
        await context.SaveChangesAsync(TestToken);

        return context;
    }

    private sealed record Traversal(
        int[] Ids,
        bool[] HasNextPage,
        bool[] HasPreviousPage,
        int?[] TotalCounts,
        PastEnd PastEnd);

    private sealed record PastEnd(int Count, bool HasNextPage, bool HasPreviousPage);

    private sealed record Jumps((int Page, int Id)[] Expected, (int Page, int Id)[] Actual);

    public enum TitleSet
    {
        Long,
        Escapes,
        Mixed
    }

    public abstract class SessionIdentity
    {
        public int Id { get; set; }
    }

    public class Session : SessionIdentity
    {
        public int ParentId { get; set; }

        public int Bucket { get; set; }

        public string? Title { get; set; }
    }

    public class SessionRow : SessionIdentity
    {
        public string? Title { get; set; }
    }

    public class StringCursorContext(string connectionString) : DbContext
    {
        public DbSet<Session> Sessions { get; set; }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.UseNpgsql(connectionString);
        }
    }
}
