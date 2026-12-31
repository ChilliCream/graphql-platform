using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Data.Projections.Expressions.Optimizers;

public sealed class QueryablePagingProjectionOptimizerTests
{
    [Theory]
    [InlineData("users { nodes { orderCount } }", 2)]
    [InlineData("users { edges { node { orderCount } } }", 2)]
    [InlineData("usersOffset { items { orderCount } }", 2)]
    [InlineData("users { nodes { orderCount } edges { node { orderCount } } }", 4)]
    [InlineData("users { nodes { friends { nodes { friends { nodes { orderCount } } } } } }", 2)]
    public async Task RewriteSelection_Should_ResolveFieldOncePerEntity_When_EntitiesAreSelected(
        string selection,
        int expectedCalls)
    {
        // arrange
        var counter = new ResolverCounter();

        // act
        var result = await ExecuteAsync(counter, selection, skip: false, precedingConditions: 0);

        // assert
        Assert.Empty(result.ExpectOperationResult().Errors);
        Assert.Equal(expectedCalls, counter.Count);
    }

    [Theory]
    [InlineData("users { nodes @skip(if: $skip) { orderCount } }")]
    [InlineData("users { nodes @include(if: $include) { orderCount } }")]
    [InlineData("users { ... @skip(if: $skip) { nodes { orderCount } } }")]
    [InlineData("users { edges @skip(if: $skip) { node { orderCount } } }")]
    [InlineData("users { edges { node @skip(if: $skip) { orderCount } } }")]
    [InlineData("usersOffset { items @skip(if: $skip) { orderCount } }")]
    public async Task RewriteSelection_Should_NotResolveEntityField_When_EntitiesAreSkipped(
        string selection)
    {
        // arrange
        var counter = new ResolverCounter();

        // act
        var result = await ExecuteAsync(counter, selection, skip: true, precedingConditions: 0);

        // assert
        Assert.Empty(result.ExpectOperationResult().Errors);
        Assert.Equal(0, counter.Count);
    }

    [Theory]
    [InlineData("users(first: 1)", "nodes @skip(if: $skip) { name }", "nodes", true, 0)]
    [InlineData("users(first: 1)", "nodes @skip(if: $skip) { name }", "nodes", false, 0)]
    [InlineData("users(first: 1)", "... @skip(if: $skip) { nodes { name } }", "nodes", true, 0)]
    [InlineData("users(first: 1)", "... @skip(if: $skip) { nodes { name } }", "nodes", false, 0)]
    [InlineData("users(first: 1)", "edges @skip(if: $skip) { node { name } }", "nodes", true, 0)]
    [InlineData("users(first: 1)", "edges @skip(if: $skip) { node { name } }", "nodes", false, 0)]
    [InlineData("users(first: 1)", "edges { node @skip(if: $skip) { name } }", "nodes", true, 0)]
    [InlineData("users(first: 1)", "edges { node @skip(if: $skip) { name } }", "nodes", false, 0)]
    [InlineData("usersOffset(take: 1)", "items @skip(if: $skip) { name }", "items", true, 0)]
    [InlineData("usersOffset(take: 1)", "items @skip(if: $skip) { name }", "items", false, 0)]
    [InlineData("users(first: 1)", "nodes @skip(if: $skip) { name }", "nodes", true, 64)]
    [InlineData("users(first: 1)", "edges { node @skip(if: $skip) { name } }", "nodes", true, 64)]
    public async Task RewriteSelection_Should_ProjectMemberOnlyIfIncluded_When_EntityIsConditional(
        string pagedField,
        string entitySelection,
        string listField,
        bool skip,
        int precedingConditions)
    {
        // arrange
        var counter = new ResolverCounter();

        // act
        var result = await ExecuteAsync(
            counter,
            $"page: {pagedField} {{ {entitySelection} check: {listField} {{ isNameProjected }} }}",
            skip,
            precedingConditions);

        // assert
        using var document = JsonDocument.Parse(result.ToJson());
        var isNameProjected = document.RootElement
            .GetProperty("data")
            .GetProperty("page")
            .GetProperty("check")[0]
            .GetProperty("isNameProjected")
            .GetBoolean();
        Assert.Equal(!skip, isNameProjected);
    }

    private static async Task<IExecutionResult> ExecuteAsync(
        ResolverCounter counter,
        string selection,
        bool skip,
        int precedingConditions)
    {
        var executor = await new ServiceCollection()
            .AddSingleton(counter)
            .AddGraphQL()
            .AddProjections()
            .AddQueryType<Query>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var conditions = Enumerable.Range(0, precedingConditions).ToArray();
        var variableValues = new Dictionary<string, object?>
        {
            ["skip"] = skip,
            ["include"] = !skip
        };

        foreach (var condition in conditions)
        {
            variableValues.Add($"c{condition}", false);
        }

        var variableDefinitions = string.Concat(conditions.Select(c => $" $c{c}: Boolean!"));
        var conditionalSelections = string.Concat(
            conditions.Select(c => $" c{c}: __typename @skip(if: $c{c})"));

        return await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    $$"""
                    query($skip: Boolean! $include: Boolean!{{variableDefinitions}}) {
                      {{conditionalSelections}}
                      {{selection}}
                      skipped: __typename @skip(if: $skip)
                      included: __typename @include(if: $include)
                    }
                    """)
                .SetVariableValues(variableValues)
                .Build(),
            TestContext.Current.CancellationToken);
    }

    public class Query
    {
        [UsePaging]
        [UseProjection]
        public IQueryable<User> GetUsers() => User.All.AsQueryable();

        [UseOffsetPaging]
        [UseProjection]
        public IQueryable<User> GetUsersOffset() => User.All.AsQueryable();
    }

    public sealed class ResolverCounter
    {
        private int _count;

        public int Count => _count;

        public void Increment() => Interlocked.Increment(ref _count);
    }

    public class User
    {
        public static readonly User[] All =
        [
            new() { Id = 1, Name = "a" },
            new() { Id = 2, Name = "b" }
        ];

        public int Id { get; set; }

        public string? Name { get; set; }

        public bool GetIsNameProjected() => Name is not null;

        [UsePaging]
        public IEnumerable<User> GetFriends() => [new() { Id = Id }];

        public Task<int> GetOrderCount(ResolverCounter counter)
        {
            counter.Increment();

            return Task.FromResult(0);
        }
    }
}
