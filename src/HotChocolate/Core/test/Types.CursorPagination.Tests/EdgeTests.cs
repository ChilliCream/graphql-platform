using HotChocolate.Execution;
using HotChocolate.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types.Pagination;

public sealed class EdgeTests
{
    [InlineData("abc", "cde")]
    [InlineData("cde", null)]
    [Theory]
    public void CreateEdge_ArgumentsArePassedCorrectly(
        string cursor, string? node)
    {
        // arrange
        // act
        var edge = new Edge<string>(node!, cursor);

        // assert
        Assert.Equal(cursor, edge.Cursor);
        Assert.Equal(node, edge.Node);
    }

    [Fact]
    public void CreateEdge_CursorIsNull_ArgumentNullException_1()
    {
        // arrange
        // act
        void Action() => new Edge<string>("abc", default(string)!);

        // assert
        Assert.Throws<ArgumentNullException>(Action);
    }

    [Fact]
    public void CreateEdge_CursorIsNull_ArgumentNullException_2()
    {
        // arrange
        // act
        void Action() => new Edge<string>("abc", default(Func<string, string>)!);

        // assert
        Assert.Throws<ArgumentNullException>(Action);
    }

    [Fact]
    public void CreateEdge_ResolveCursorByIndex_ArgumentNullException()
    {
        // arrange
        // act
        void Action() => new Edge<string>("abc", 1, default!);

        // assert
        Assert.Throws<ArgumentNullException>(Action);
    }

    [Fact]
    public void CreateEdge_CursorIsEmpty_ArgumentException()
    {
        // arrange
        // act
        void Action() => new Edge<string>("abc", string.Empty);

        // assert
        Assert.Throws<ArgumentException>(Action);
    }

    [Fact]
    public void CreateEdge_ResolveCursorByIndex_UsesIndex()
    {
        // arrange
        // act
        var edge = new Edge<string>("abc", 2, index => $"cursor:{index}");

        // assert
        Assert.Equal("abc", edge.Node);
        Assert.Equal("cursor:2", edge.Cursor);
    }

    [Fact]
    public async Task Extend_Edge_Type_And_Inject_Edge_Value_Schema()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddTypeExtension<UsersEdgeExtensions>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Extend_Edge_Type_And_Inject_Edge_Value_Request()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddTypeExtension<UsersEdgeExtensions>()
            .ExecuteRequestAsync(
                "{ users { edges { test } } }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    public class Query
    {
        [UsePaging]
        public IEnumerable<User> GetUsers() => [new User(name: "Hello")];
    }

    [ExtendObjectType("UsersEdge")]
    public class UsersEdgeExtensions
    {
        public string Test([Parent] Edge<User> edge)
        {
            return edge.Node.Name;
        }
    }

    public class User(string name)
    {
        public string Name { get; set; } = name;
    }
}
