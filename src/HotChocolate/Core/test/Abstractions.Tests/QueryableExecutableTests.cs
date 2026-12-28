using System.Collections;
using System.Linq.Expressions;

namespace HotChocolate;

public static class QueryableExecutableTests
{
    [Fact]
    public static void Queryable_Is_Null_Throws_ArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => Executable.From(((IQueryable<string>?)null)!));
    }

    [Fact]
    public static void Queryable_Print()
    {
        // arrange
        var query = Array.Empty<string>().AsQueryable();

        // act
        var executable = Executable.From(query, _ => "foo");

        // assert
        Assert.Equal("foo", executable.Print());
    }

    [Fact]
    public static void Queryable_Print_Snapshot()
    {
        // arrange
        var query = Array.Empty<string>().AsQueryable();

        // act
        var executable = Executable.From(query);

        // assert
        executable.Print()
            .MatchInlineSnapshot(
                """
                System.String[]
                """);
    }

    [Fact]
    public static void Queryable_Source_Is_Queryable()
    {
        // arrange
        var query = Array.Empty<string>().AsQueryable();
        var executable = Executable.From(query);

        // act
        var source = executable.Source;

        // assert
        Assert.Equal(query, source);
    }

    [Fact]
    public static void Queryable_Source_T_Is_Queryable()
    {
        // arrange
        var query = Array.Empty<string>().AsQueryable();
        var executable = Executable.From(query);

        // act
        // ReSharper disable once RedundantCast
        var source = executable.Source;

        // assert
        Assert.Equal(query, source);
    }

    [Fact]
    public static void Queryable_IsInMemory_True()
    {
        // arrange
        var query = Array.Empty<string>().AsQueryable();
        var executable = Executable.From(query);

        // act
        var isInMemory = executable.IsInMemory;

        // assert
        Assert.True(isInMemory);
    }

    [Fact]
    public static async Task EmptyList_FirstOrDefault_Null()
    {
        // arrange
        var query = Array.Empty<string>().AsQueryable();

        // act
        var result = await Executable.From(query).FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Null(result);
    }

    [Fact]
    public static async Task List_FirstOrDefault_A()
    {
        // arrange
        var query = new[] { "a", "b" };

        // act
        var result = await Executable.From(query).FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("a", result);
    }

    [Fact]
    public static async Task EmptyAsyncEnumerable_FirstOrDefault_Null()
    {
        // arrange
        IQueryable<string> query = new EmptyAsyncEnumerable();

        // act
        var result = await Executable.From(query).FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Null(result);
    }

    [Fact]
    public static async Task ListAsyncEnumerable_FirstOrDefault_A()
    {
        // arrange
        IQueryable<string> query = new ListAsyncEnumerable(["a", "b"]);

        // act
        var result = await Executable.From(query).FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("a", result);
    }

    [Fact]
    public static async Task EmptyList_SingleOrDefault_Null()
    {
        // arrange
        var query = Array.Empty<string>().AsQueryable();

        // act
        var result = await Executable.From(query).SingleOrDefaultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Null(result);
    }

    [Fact]
    public static async Task List_SingleOrDefault_A()
    {
        // arrange
        var query = new[] { "a" };

        // act
        var result = await Executable.From(query).FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("a", result);
    }

    [Fact]
    public static async Task List_SingleOrDefault_Throw()
    {
        // arrange
        var query = new[] { "a", "b" };

        // act
        async Task Error() => await Executable.From(query).SingleOrDefaultAsync();

        // assert
        await Assert.ThrowsAsync<InvalidOperationException>(Error);
    }

    [Fact]
    public static async Task EmptyAsyncEnumerable_SingleOrDefault_Null()
    {
        // arrange
        IQueryable<string> query = new EmptyAsyncEnumerable();

        // act
        var result = await Executable.From(query).FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Null(result);
    }

    [Fact]
    public static async Task ListAsyncEnumerable_SingleOrDefault_A()
    {
        // arrange
        IQueryable<string> query = new ListAsyncEnumerable(["a"]);

        // act
        var result = await Executable.From(query).FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("a", result);
    }

    [Fact]
    public static async Task ListAsyncEnumerable_SingleOrDefault_Throw()
    {
        // arrange
        IQueryable<string> query = new ListAsyncEnumerable(["a", "b"]);

        // act
        async Task Error() => await Executable.From(query).SingleOrDefaultAsync();

        // assert
        await Assert.ThrowsAsync<InvalidOperationException>(Error);
    }

    [Fact]
    public static async Task List_ToListAsync()
    {
        // arrange
        var query = new[] { "a", "b" }.AsQueryable();

        // act
        var result = await Executable.From(query).ToListAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Collection(
            result,
            r => Assert.Equal("a", r),
            r => Assert.Equal("b", r));
    }

    [Fact]
    public static async Task ListAsyncEnumerable_ToListAsync()
    {
        // arrange
        IQueryable<string> query = new ListAsyncEnumerable(["a", "b"]);

        // act
        var result = await Executable.From(query).ToListAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Collection(
            result,
            r => Assert.Equal("a", r),
            r => Assert.Equal("b", r));
    }

    [Fact]
    public static async Task List_ToAsyncEnumerable()
    {
        // arrange
        var query = new[] { "a", "b" }.AsQueryable();

        // act
        var result = Executable.From(query).ToAsyncEnumerable(TestContext.Current.CancellationToken);

        // assert
        await foreach (var item in result)
        {
            Assert.True(item is "a" or "b");
        }
    }

    [Fact]
    public static async Task ListAsyncEnumerable_ToAsyncEnumerable()
    {
        // arrange
        IQueryable<string> query = new ListAsyncEnumerable(["a", "b"]);

        // act
        var result = Executable.From(query).ToAsyncEnumerable(TestContext.Current.CancellationToken);

        // assert
        await foreach (var item in result)
        {
            Assert.True(item is "a" or "b");
        }
    }

    [Fact]
    public static async Task List_WithSource()
    {
        // arrange
        var query = new[] { "a", "b" }.AsQueryable();
        var executableA = Executable.From(query);

        // act
        var executableB = executableA.WithSource(new[] { "a", "b", "c" }.AsQueryable());

        // assert
        Assert.NotEqual(executableA, executableB);

        Assert.Collection(
            await executableA.ToListAsync(TestContext.Current.CancellationToken),
            r => Assert.Equal("a", r),
            r => Assert.Equal("b", r));

        Assert.Collection(
            await executableB.ToListAsync(TestContext.Current.CancellationToken),
            r => Assert.Equal("a", r),
            r => Assert.Equal("b", r),
            r => Assert.Equal("c", r));
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("FirstOrDefault")]
    [InlineData("SingleOrDefault")]
    [InlineData("ToList")]
    [InlineData("ToAsyncEnumerable")]
    public static async Task Execute_Should_WaitForRunningQuery_When_Canceled(string method)
    {
        // arrange
        using var queryable = new BlockingQueryable();
        var executable = Executable.From(queryable);
        using var cts = new CancellationTokenSource();

        // act
        var execution = ExecuteAsync(executable, method, cts.Token);
        await queryable.Started.WaitAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        var first = await Task.WhenAny(
            execution,
            Task.Delay(200, TestContext.Current.CancellationToken));
        queryable.Release();

        // assert
        Assert.NotSame(execution, first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        Assert.True(queryable.HasEnded);
    }

    private static async Task ExecuteAsync(
        IQueryableExecutable<string> executable,
        string method,
        CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "Count":
                await executable.CountAsync(cancellationToken);
                break;

            case "FirstOrDefault":
                await executable.FirstOrDefaultAsync(cancellationToken);
                break;

            case "SingleOrDefault":
                await executable.SingleOrDefaultAsync(cancellationToken);
                break;

            case "ToList":
                await executable.ToListAsync(cancellationToken);
                break;

            default:
                await foreach (var _ in executable.ToAsyncEnumerable(cancellationToken))
                {
                }

                break;
        }
    }

    /// <summary>
    /// A synchronous data source whose queries run until they are released.
    /// </summary>
    private sealed class BlockingQueryable : IQueryable<string>, IQueryProvider, IDisposable
    {
        private readonly TaskCompletionSource _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _released = new();
        private volatile bool _hasEnded;

        public Task Started => _started.Task;

        public bool HasEnded => _hasEnded;

        public Type ElementType => typeof(string);

        public Expression Expression => Expression.Constant(this, typeof(IQueryable<string>));

        public IQueryProvider Provider => this;

        public void Release() => _released.Set();

        public IEnumerator<string> GetEnumerator()
        {
            Run();
            return Enumerable.Repeat("a", 1).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public TResult Execute<TResult>(Expression expression)
        {
            Run();
            return typeof(TResult) == typeof(int) ? (TResult)(object)1 : (TResult)(object)"a";
        }

        public object Execute(Expression expression)
            => throw new NotSupportedException();

        public IQueryable CreateQuery(Expression expression)
            => throw new NotSupportedException();

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
            => throw new NotSupportedException();

        public void Dispose() => _released.Dispose();

        private void Run()
        {
            _started.TrySetResult();
            _released.Wait(TimeSpan.FromSeconds(30));
            _hasEnded = true;
        }
    }

    private sealed class EmptyAsyncEnumerable : IQueryable<string>, IAsyncEnumerable<string>
    {
        public Type ElementType
            => throw new NotSupportedException();

        public Expression Expression
            => throw new NotSupportedException();

        public IQueryProvider Provider
            => throw new NotSupportedException();

        public IEnumerator<string> GetEnumerator()
            => throw new NotSupportedException();

        IEnumerator IEnumerable.GetEnumerator()
            => throw new NotSupportedException();

        public async IAsyncEnumerator<string> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            await new ValueTask();
            yield break;
        }
    }

    private sealed class ListAsyncEnumerable(string[] items)
        : IQueryable<string>, IAsyncEnumerable<string>
    {
        public Type ElementType
            => throw new NotSupportedException();

        public Expression Expression
            => throw new NotSupportedException();

        public IQueryProvider Provider
            => throw new NotSupportedException();

        public IEnumerator<string> GetEnumerator()
            => throw new NotSupportedException();

        IEnumerator IEnumerable.GetEnumerator()
            => throw new NotSupportedException();

        public async IAsyncEnumerator<string> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            await new ValueTask();

            foreach (var item in items)
            {
                yield return item;
            }
        }
    }
}
