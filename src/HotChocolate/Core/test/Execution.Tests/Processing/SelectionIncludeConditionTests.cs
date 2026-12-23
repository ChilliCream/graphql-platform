using HotChocolate.Language;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace HotChocolate.Execution.Processing;

public sealed class SelectionIncludeConditionTests
{
    [Fact]
    public void Skip_True_Is_Visible_False()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();
        var visibility = new SelectionIncludeCondition(skip: new BooleanValueNode(true));

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.False(visible);
    }

    [Fact]
    public void Skip_Var_True_Is_Visible_False()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();
        variableValues.Setup(t => t.GetValue<BooleanValueNode>("b")).Returns(BooleanValueNode.True);
        var visibility = new SelectionIncludeCondition(skip: new VariableNode("b"));

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.False(visible);
    }

    [Fact]
    public void Skip_False_Is_Visible_True()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();
        var visibility = new SelectionIncludeCondition(skip: new BooleanValueNode(false));

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.True(visible);
    }

    [Fact]
    public void Skip_Var_False_Is_Visible_True()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();
        variableValues.Setup(t => t.GetValue<BooleanValueNode>("b")).Returns(BooleanValueNode.False);
        var visibility = new SelectionIncludeCondition(skip: new VariableNode("b"));

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.True(visible);
    }

    [Fact]
    public void Include_True_Is_Visible_True()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();
        var visibility = new SelectionIncludeCondition(include: new BooleanValueNode(true));

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.True(visible);
    }

    [Fact]
    public void Include_Var_True_Is_Visible_True()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();
        variableValues.Setup(t => t.GetValue<BooleanValueNode>("b")).Returns(BooleanValueNode.True);
        var visibility = new SelectionIncludeCondition(include: new VariableNode("b"));

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.True(visible);
    }

    [Fact]
    public void Include_False_Is_Visible_False()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();
        var visibility = new SelectionIncludeCondition(include: new BooleanValueNode(false));

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.False(visible);
    }

    [Fact]
    public void Include_Var_False_Is_Visible_False()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();
        variableValues.Setup(t => t.GetValue<BooleanValueNode>("b")).Returns(BooleanValueNode.False);
        var visibility = new SelectionIncludeCondition(include: new VariableNode("b"));

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.False(visible);
    }

    [Fact]
    public void Parent_Visible_True()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();

        var parent = new SelectionIncludeCondition(
            include: new BooleanValueNode(true));

        var visibility = new SelectionIncludeCondition(
            include: new BooleanValueNode(true),
            parent: parent);

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.True(visible);
    }

    [Fact]
    public void Parent_Visible_False()
    {
        // arrange
        var variableValues = new Mock<IVariableValueCollection>();

        var parent = new SelectionIncludeCondition(
            include: new BooleanValueNode(false));

        var visibility = new SelectionIncludeCondition(
            include: new BooleanValueNode(true),
            parent: parent);

        // act
        var visible = visibility.IsTrue(variableValues.Object);

        // assert
        Assert.False(visible);
    }

    [Fact]
    public void Include_Is_String_GraphQLException()
    {
        // arrange
        // act
        void Action()
            => new SelectionIncludeCondition(
                include: new StringValueNode("abc"));

        // assert
        Assert.Throws<ArgumentException>(Action);
    }

    [Fact]
    public void Skip_Is_String_GraphQLException()
    {
        // arrange
        // act
        void Action()
            => new SelectionIncludeCondition(
                skip: new StringValueNode("abc"));

        // assert
        Assert.Throws<ArgumentException>(Action);
    }

    [Fact]
    public void Equals_Include_True_vs_True()
    {
        // arrange
        var a = new SelectionIncludeCondition(
            include: new BooleanValueNode(true));

        var b = new SelectionIncludeCondition(
            include: new BooleanValueNode(true));

        // act
        var equals = a.Equals(b);

        // assert
        Assert.True(equals);
    }

    [Fact]
    public void Equals_Include_True_vs_False()
    {
        // arrange
        var a = new SelectionIncludeCondition(
            include: new BooleanValueNode(true));

        var b = new SelectionIncludeCondition(
            include: new BooleanValueNode(false));

        // act
        var equals = a.Equals(b);

        // assert
        Assert.False(equals);
    }

    [Fact]
    public void Equals_Include_True_vs_Variable()
    {
        // arrange
        var a = new SelectionIncludeCondition(
            include: new BooleanValueNode(true));

        var b = new SelectionIncludeCondition(
            include: new VariableNode("b"));

        // act
        var equals = a.Equals(b);

        // assert
        Assert.False(equals);
    }

    [Fact]
    public void Equals_Include_Variable_A_vs_Variable_B()
    {
        // arrange
        var a = new SelectionIncludeCondition(
            include: new VariableNode("a"));

        var b = new SelectionIncludeCondition(
            include: new VariableNode("b"));

        // act
        var equals = a.Equals(b);

        // assert
        Assert.False(equals);
    }

    [Fact]
    public void Equals_Include_Variable_A_vs_Variable_A()
    {
        // arrange
        var a = new SelectionIncludeCondition(
            include: new VariableNode("a"));

        var b = new SelectionIncludeCondition(
            include: new VariableNode("a"));

        // act
        var equals = a.Equals(b);

        // assert
        Assert.True(equals);
    }

    [Fact]
    public async Task Skip_True_Include_True_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query {
                                person @skip(if: true) @include(if: true) {
                                    name
                                }
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "skip": true,
                              "include": true
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Skip_Include_Merge_Issue_6550_True()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query($shouldSkip: Boolean! = true) {
                                person @skip(if: $shouldSkip) {
                                    a: name
                                }
                                person @skip(if: $shouldSkip) {
                                    b: name
                                }
                                person @skip(if: $shouldSkip) {
                                    c: name
                                }
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "shouldSkip": true
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Skip_Include_Merge_Issue_6550_False()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query($shouldSkip: Boolean! = true) {
                                person @skip(if: $shouldSkip) {
                                    a: name
                                }
                                person @skip(if: $shouldSkip) {
                                    b: name
                                }
                                person @skip(if: $shouldSkip) {
                                    c: name
                                }
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "shouldSkip": false
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "person": {
                  "a": "hello",
                  "b": "hello",
                  "c": "hello"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Variables_Skip_True_Include_True_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query($skip: Boolean! $include: Boolean!) {
                                person @skip(if: $skip) @include(if: $include) {
                                    name
                                }
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "skip": true,
                              "include": true
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Skip_True_Include_False_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query {
                                person @skip(if: true) @include(if: false) {
                                    name
                                }
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Variables_Skip_True_Include_False_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query($skip: Boolean! $include: Boolean!) {
                                person @skip(if: $skip) @include(if: $include) {
                                    name
                                }
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "skip": true,
                              "include": false
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Skip_False_Include_False_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query {
                                person @skip(if: false) @include(if: false) {
                                    name
                                }
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Variables_Skip_False_Include_False_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query($skip: Boolean! $include: Boolean!) {
                                person @skip(if: $skip) @include(if: $include) {
                                    name
                                }
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "skip": false,
                              "include": false
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Skip_False_Include_True_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query {
                                person @skip(if: false) @include(if: true) {
                                    name
                                }
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "person": {
                  "name": "hello"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Variables_Skip_False_Include_True_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query($skip: Boolean! $include: Boolean!) {
                                person @skip(if: $skip) @include(if: $include) {
                                    name
                                }
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "skip": false,
                              "include": true
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "person": {
                  "name": "hello"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Skip_True_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query {
                                person @skip(if: true) {
                                    name
                                }
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Variables_Skip_True_Should_Be_Empty_Result()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query($skip: Boolean!) {
                                person @skip(if: $skip){
                                    name
                                }
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "skip": true
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    [Fact]
    public async Task Nested_Skips()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ModifyPagingOptions(o => o.RequirePagingBoundaries = false)
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query {
                                persons @skip(if: true) {
                                    nodes @include(if: true) @skip(if: false) {
                                        name
                                    }
                                }
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
                "data": {}
            }
            """);
    }

    // https://github.com/ChilliCream/graphql-platform/issues/6050
    [Fact]
    public async Task Issue_6050()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument(
                            """
                            query($permission: Boolean!) {
                                person {
                                    ...A
                                    ...B @include(if: $permission)
                                    __typename
                                }
                            }

                            fragment A on Person {
                                name
                                __typename
                            }

                            fragment B on Person {
                                address
                                __typename
                            }
                            """)
                        .SetVariableValues(
                            """
                            {
                              "permission": false
                            }
                            """)
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "person": {
                  "name": "hello",
                  "__typename": "Person"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Complementary_Fragment_Spreads_Should_Use_Full_Fragment_When_Minimal_Is_False()
    {
        // arrange
        var result = await ExecuteComplementaryFragmentQueryAsync(minimal: false);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "series": [
                  {
                    "streams": [
                      {
                        "__typename": "Stream",
                        "id": "stream-1",
                        "hasDrm": true,
                        "title": "Stream One",
                        "publishedAt": "2026-01-01"
                      }
                    ]
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Complementary_Fragment_Spreads_Should_Use_Minimal_Fragment_When_Minimal_Is_True()
    {
        // arrange
        var result = await ExecuteComplementaryFragmentQueryAsync(minimal: true);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "series": [
                  {
                    "streams": [
                      {
                        "__typename": "Stream",
                        "id": "stream-1",
                        "hasDrm": true
                      }
                    ]
                  }
                ]
              }
            }
            """);
    }

    private static async Task<IExecutionResult> ExecuteComplementaryFragmentQueryAsync(bool minimal)
    {
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(
                """
                type Query {
                  series: [Series!]!
                }

                type Series {
                  id: ID!
                  streams: [Stream!]!
                }

                type Stream {
                  id: ID!
                  title: String
                  hasDrm: Boolean
                  publishedAt: String
                }
                """)
            .AddResolver<Query>()
            .Create();

        return await schema.MakeExecutable().ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query TestQuery($minimal: Boolean = false) {
                      series {
                        streams {
                          __typename
                          ...streamFields
                        }
                      }
                    }

                    fragment streamFields on Stream {
                      __typename
                      ...MinimalStream @include(if: $minimal)
                      ...FullStream @skip(if: $minimal)
                    }

                    fragment MinimalStream on Stream {
                      id
                      hasDrm
                    }

                    fragment FullStream on Stream {
                      id
                      title
                      hasDrm
                      publishedAt
                    }
                    """)
                .SetVariableValues(
                    $$"""
                    {
                      "minimal": {{minimal.ToString().ToLowerInvariant()}}
                    }
                    """)
                .Build());
    }

    public sealed class Query
    {
        public Person Person() => new Person();

        [UsePaging]
        public Person[] Persons() => [new Person()];

        public Series[] Series() => [new Series()];
    }

    public sealed class Person
    {
        public string Name { get; } = "hello";

        public string Address { get; } = "world";
    }

    public sealed class Series
    {
        public string Id { get; } = "series-1";

        public Stream[] Streams() => [new Stream()];
    }

    public sealed class Stream
    {
        public string Id { get; } = "stream-1";

        public string Title { get; } = "Stream One";

        public bool HasDrm { get; } = true;

        public string PublishedAt { get; } = "2026-01-01";
    }
}
