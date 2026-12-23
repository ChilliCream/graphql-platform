using GreenDonut.Data;
using System.Collections.Immutable;
using HotChocolate.Data.Sorting.Expressions;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Data.Sorting;

public sealed class SortingContextTests
{
    [Fact]
    public async Task GetFields_Should_ReturnScalarField()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test(order: { title: DESC }) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(context);
        var field = Assert.Single(Assert.Single(context.GetFields()));
        var operation = Assert.IsType<SortingValue>(field.Value).Value;
        Assert.Equal("title", field.Field.Name);
        Assert.Equal("DESC", operation);
    }

    [Fact]
    public async Task When_Sorting_Is_Empty_IsDefined_Should_Be_False()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
              test {
                title
              }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(context);
        Assert.False(context.IsDefined);
    }

    [Fact]
    public async Task When_Sorting_Is_Set_IsDefined_Should_Be_True()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
              test(order: { title: DESC }) {
                title
              }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(context);
        Assert.True(context.IsDefined);
    }

    [Fact]
    public async Task GetFields_Should_ReturnMultipleScalarField()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test(order: [{ title: DESC }, { pages: DESC }]) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(context);
        Assert.Equal(2, context.GetFields().Count);
        var field = Assert.Single(context.GetFields()[0]);
        var operation = Assert.IsType<SortingValue>(field.Value).Value;
        Assert.Equal("title", field.Field.Name);
        Assert.Equal("DESC", operation);
    }

    [Fact]
    public async Task GetFields_Should_ReturnDeepScalarField()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test(order: { author: { name: DESC }}) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(context);
        var field = Assert.Single(Assert.Single(context.GetFields()));
        var name =
            Assert.Single(Assert.IsType<SortingInfo>(field.Value).GetFields());
        var operation = Assert.IsType<SortingValue>(name.Value).Value;
        Assert.Equal("author", field.Field.Name);
        Assert.Equal("name", name.Field.Name);
        Assert.Equal("DESC", operation);
    }

    [Fact]
    public async Task Handled_Should_EnableSortingExecution()
    {
        IImmutableDictionary<string, object?>? localContextData = null;
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    x.GetSortingContext()?.Handled(false);
                    localContextData = x.LocalContextData.Add("foo", true);

                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test(order: { title: DESC }) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(localContextData);
        Assert.False(localContextData.ContainsKey(QueryableSortProvider.SkipSortingKey));
    }

    [Fact]
    public async Task Handled_Should_DisableSortingExecutionByDefault()
    {
        IImmutableDictionary<string, object?>? localContextData = null;
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    x.GetSortingContext();
                    localContextData = x.LocalContextData.Add("foo", true);

                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test(order: { title: DESC }) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(localContextData);
        Assert.True(localContextData.ContainsKey(QueryableSortProvider.SkipSortingKey));
    }

    [Fact]
    public async Task GetSortingContext_ReturnNullWhenNoSorting()
    {
        var obj = new object();

        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .Resolve(x =>
                {
                    obj = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.Null(obj);
    }

    [Fact]
    public async Task SortingContext_Should_SerializeAllOperations()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test(order: [{ title: DESC }, { author: { name: DESC } }]) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(context);
        context.ToList().MatchSnapshot();
    }

    [Fact]
    public async Task SortingContext_Should_NotFail_When_SortingArgumentIsNotProvided()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(context);
        context.ToList().MatchSnapshot();
    }

    [Fact]
    public async Task SortingContext_Should_NotFail_When_SortingArgumentHasAListValue()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting<TestSortType>()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                test(order: {title: 1, id: [1,2,3], author: [{name:DESC}]}) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(context);
        context.ToList().MatchSnapshot();
    }

    [Theory]
    [InlineData(
        "{ author: { name: ASC }, title: ASC }",
        "{t => t.Author.Name:ASC,t => t.Title:ASC}")]
    [InlineData(
        "[{ author: { name: ASC } }, { title: ASC }]",
        "{t => t.Author.Name:ASC,t => t.Title:ASC}")]
    [InlineData(
        "{ author: { id: ASC }, id: ASC }",
        "{t => t.Author.Id:ASC,t => t.Id:ASC}")]
    [InlineData(
        "{ title: ASC, author: { name: ASC } }",
        "{t => t.Title:ASC,t => t.Author.Name:ASC}")]
    public async Task AsSortDefinition_Should_KeepEveryField_When_FieldFollowsNestedObject(
        string order,
        string expected)
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var query =
            $$"""
            {
                test(order: {{order}}) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // act
        var sortDefinition = context?.AsSortDefinition<Book>();

        // assert
        Assert.Equal(expected, sortDefinition?.ToString());
    }

    [Fact]
    public async Task AsSortDefinition_Should_KeepEveryField_When_FieldFollowsDeeperNestedObject()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Shelf>>>()
                .UseSorting()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Shelf>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        const string query =
            """
            {
                test(order: { book: { author: { name: ASC }, title: ASC } }) {
                    id
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // act
        var sortDefinition = context?.AsSortDefinition<Shelf>();

        // assert
        Assert.Equal(
            "{t => t.Book.Author.Name:ASC,t => t.Book.Title:ASC}",
            sortDefinition?.ToString());
    }

    [Fact]
    public async Task AsSortDefinition_Should_IncludeExpressionField_When_FieldIsDefinedByExpression()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Book>>>()
                .UseSorting<ExpressionSortType>()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Book>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        const string query =
            """
            {
                test(order: [{ total: DESC }, { title: ASC }]) {
                    title
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // act
        var sortDefinition = context?.AsSortDefinition<Book>();

        // assert
        Assert.Equal(
            "{t => (t.Pages * t.Chapters):DESC,t => t.Title:ASC}",
            sortDefinition?.ToString());
    }

    [Fact]
    public async Task AsSortDefinition_Should_SortByExpression_When_ExpressionFieldIsOnNestedType()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Shelf>>>()
                .UseSorting<ShelfExpressionSortType>()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Shelf>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        const string query =
            """
            {
                test(order: { book: { total: DESC } }) {
                    id
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        Shelf[] shelves =
        [
            new() { Id = 1, Book = new Book { Pages = 5, Chapters = 5 } },
            new() { Id = 2, Book = new Book { Pages = 10, Chapters = 1 } },
            new() { Id = 3, Book = new Book { Pages = 2, Chapters = 8 } }
        ];

        // act
        var sortDefinition = context?.AsSortDefinition<Shelf>();
        var ordered = shelves.AsQueryable().OrderBy(sortDefinition).Select(t => t.Id).ToArray();

        // assert
        Assert.Equal(
            "{t => (t.Book.Pages * t.Book.Chapters):DESC}",
            sortDefinition?.ToString());
        Assert.Equal([1, 3, 2], ordered);
    }

    [Fact]
    public async Task AsSortDefinition_Should_SortByMethod_When_FieldIsBoundToMethod()
    {
        // arrange
        ISortingContext? context = null;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(x => x
                .Name("Query")
                .Field("test")
                .Type<ListType<ObjectType<Item>>>()
                .UseSorting<ItemMethodSortType>()
                .Resolve(x =>
                {
                    context = x.GetSortingContext();
                    return Array.Empty<Item>();
                }))
            .AddSorting()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        const string query =
            """
            {
                test(order: { total: DESC }) {
                    id
                }
            }
            """;

        await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        Item[] items =
        [
            new() { Id = 1, Name = "c", Price = 4, Quantity = 4 },
            new() { Id = 2, Name = "a", Price = 5, Quantity = 5 },
            new() { Id = 3, Name = "b", Price = 10, Quantity = 1 }
        ];

        // act
        var sortDefinition = context?.AsSortDefinition<Item>();
        var ordered = items.AsQueryable().OrderBy(sortDefinition).Select(t => t.Id).ToArray();

        // assert
        Assert.Equal("{t => t.GetTotal():DESC}", sortDefinition?.ToString());
        Assert.Equal([2, 1, 3], ordered);
    }

    public class ShelfExpressionSortType : SortInputType<Shelf>
    {
        protected override void Configure(ISortInputTypeDescriptor<Shelf> descriptor)
        {
            descriptor.BindFieldsExplicitly();
            descriptor.Field(x => x.Book).Type<BookTotalSortType>();
        }
    }

    public class BookTotalSortType : SortInputType<Book>
    {
        protected override void Configure(ISortInputTypeDescriptor<Book> descriptor)
        {
            descriptor.BindFieldsExplicitly();
            descriptor.Field(x => x.Pages * x.Chapters).Name("total");
        }
    }

    public class ItemMethodSortType : SortInputType<Item>
    {
        protected override void Configure(ISortInputTypeDescriptor<Item> descriptor)
        {
            descriptor.BindFieldsExplicitly();
            descriptor
                .Field("total")
                .Type<DefaultSortEnumType>()
                .Extend()
                .Configuration
                .Member = typeof(Item).GetMethod(nameof(Item.GetTotal));
        }
    }

    public class Item
    {
        public int Id { get; set; }

        public string? Name { get; set; }

        public int Price { get; set; }

        public int Quantity { get; set; }

        public int GetTotal() => Price * Quantity;
    }

    public class ExpressionSortType : SortInputType<Book>
    {
        protected override void Configure(ISortInputTypeDescriptor<Book> descriptor)
        {
            descriptor.BindFieldsExplicitly();
            descriptor.Field(x => x.Pages * x.Chapters).Name("total");
            descriptor.Field(x => x.Title);
        }
    }

    public class TestSortType : SortInputType<Book>
    {
        protected override void Configure(ISortInputTypeDescriptor<Book> descriptor)
        {
            descriptor.Field(x => x.Id).Type<ListType<IntType>>();
            descriptor
                .Field(x => x.Author)
                .Type<NonNullType<ListType<NonNullType<SortInputType<Author>>>>>();
            descriptor.Field(x => x.Title).Type<NonNullType<IntType>>();
        }
    }

    public class Book
    {
        public int Id { get; set; }

        public string? Title { get; set; }

        public int Pages { get; set; }

        public int Chapters { get; set; }

        public bool IsActive { get; set; }

        public Author? Author { get; set; }

        public Author[]? CoAuthor { get; set; }
    }

    public class Author
    {
        public int Id { get; set; }

        public string? Name { get; set; }
    }

    public class Shelf
    {
        public int Id { get; set; }

        public Book? Book { get; set; }
    }
}
