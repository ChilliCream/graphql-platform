using System.Data.Common;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Data;

public sealed class CanceledRequestTests : IDisposable
{
    private readonly string _fileName = $"{Guid.NewGuid():N}.db";

    [Fact]
    public async Task ExecuteAsync_Should_WaitForTotalCount_When_RequestIsCanceled()
    {
        // arrange
        using var interceptor = new BlockingCountInterceptor();
        await using var services = new ServiceCollection()
            .AddDbContextPool<BookContext>(
                b => b.UseSqlite($"Data Source={_fileName}").AddInterceptors(interceptor))
            .AddGraphQL()
            .AddQueryType<BooksQuery>()
            .Services
            .BuildServiceProvider();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider
                .GetRequiredService<BookContext>()
                .Database
                .EnsureCreatedAsync(Xunit.TestContext.Current.CancellationToken);
        }

        var executor = await services
            .GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync(cancellationToken: Xunit.TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();

        // act
        var request = executor.ExecuteAsync("{ books { totalCount nodes { title } } }", cts.Token);
        await interceptor.Started.WaitAsync(Xunit.TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        var first = await Task.WhenAny(
            request,
            Task.Delay(200, Xunit.TestContext.Current.CancellationToken));
        interceptor.Release();

        // assert
        Assert.NotSame(request, first);
        await request;
        Assert.True(interceptor.HasEnded);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_fileName);
    }

    public class BooksQuery
    {
        [UsePaging(IncludeTotalCount = true)]
        public IQueryable<Book> GetBooks(BookContext context)
            => context.Books.OrderBy(t => t.Id);
    }

    /// <summary>
    /// Holds each synchronous count command until it is released.
    /// </summary>
    private sealed class BlockingCountInterceptor : DbCommandInterceptor, IDisposable
    {
        private readonly TaskCompletionSource _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _released = new();
        private volatile bool _hasEnded;

        public Task Started => _started.Task;

        public bool HasEnded => _hasEnded;

        public void Release() => _released.Set();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            if (command.CommandText.Contains("COUNT(*)", StringComparison.Ordinal))
            {
                _started.TrySetResult();
                _released.Wait(TimeSpan.FromSeconds(30));
                _hasEnded = true;
            }

            return result;
        }

        public void Dispose() => _released.Dispose();
    }
}
