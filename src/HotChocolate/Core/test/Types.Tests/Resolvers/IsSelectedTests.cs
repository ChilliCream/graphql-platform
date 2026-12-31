using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Resolvers;

public sealed class IsSelectedTests
{
    [Fact]
    public async Task IsSelected_Attribute_1_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_1 {
                            name
                            email
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_1_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_1 {
                            name
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_2_Selected_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_2 {
                            name
                            email
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_2_Selected_2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_2 {
                            name
                            password
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_2_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_2 {
                            name
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_3_Selected_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_3 {
                            name
                            email
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_3_Selected_2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_3 {
                            name
                            password
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_3_Selected_3()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_3 {
                            name
                            phoneNumber
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_3_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_3 {
                            name
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_4_Selected_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_4 {
                            name
                            email
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_4_Selected_2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_4 {
                            name
                            password
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_4_Selected_3()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_4 {
                            name
                            phoneNumber
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_4_Selected_4()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_4 {
                            name
                            address
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_4_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_4 {
                            name
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_5_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_5 {
                            email
                            category {
                                next {
                                    name
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_5_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_5 {
                            email
                            category {
                                name
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_6_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_6 {
                            email
                            category {
                                next {
                                    name
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Attribute_6_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_6 {
                            email
                            category {
                                name
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Pattern_Is_Invalid()
    {
        var snapshot = new Snapshot();

        async Task Broken() =>
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<BrokenQuery>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_6 {
                            email
                            category {
                                name
                            }
                        }
                    }
                    """);

        var ex = await Assert.ThrowsAsync<SchemaException>(Broken);

        foreach (var error in ex.Errors)
        {
            snapshot.Add(error.Message);
        }

        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task IsSelected_Context_1_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_1 {
                            name
                            email
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_1_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_1 {
                            name
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_2_Selected_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_2 {
                            name
                            email
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_2_Selected_2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_2 {
                            name
                            password
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_2_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_2 {
                            name
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_3_Selected_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_3 {
                            name
                            email
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_3_Selected_2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_3 {
                            name
                            password
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_3_Selected_3()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_3 {
                            name
                            phoneNumber
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_3_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_3 {
                            name
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_4_Selected_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_4 {
                            name
                            email
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_4_Selected_2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_4 {
                            name
                            password
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_4_Selected_3()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_4 {
                            name
                            phoneNumber
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_4_Selected_4()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_4 {
                            name
                            address
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Context_4_Not_Selected()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Context_4 {
                            name
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Select_Category_Level_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(
                    c =>
                    {
                        c.Name("Query");
                        c.Field("user")
                            .Resolve(
                                ctx =>
                                {
                                    ((IMiddlewareContext)ctx).OperationResult.SetExtension(
                                        "isSelected",
                                        ctx.Select("category").IsSelected("next"));
                                    return Query.DummyUser;
                                });
                    })
                .ExecuteRequestAsync(
                    """
                    query {
                        user {
                            name
                            category {
                                next {
                                    name
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Traverse_With_Select()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(
                    c =>
                    {
                        c.Name("Query");
                        c.Field("user")
                            .Resolve(
                                ctx =>
                                {
                                    var isTagsOnContext = ctx.IsSelected("tags");
                                    var collection = ctx.Select("tags");
                                    var isAuditOnTagsCollection = collection.IsSelected("audit");
                                    collection = collection.Select("audit");
                                    var isEditedByOnAudiCollection = collection.IsSelected("editedBy");
                                    var operationResult = ((IMiddlewareContext)ctx).OperationResult;

                                    operationResult.SetExtension(
                                        nameof(isTagsOnContext),
                                        isTagsOnContext);
                                    operationResult.SetExtension(
                                        nameof(isAuditOnTagsCollection),
                                        isAuditOnTagsCollection);
                                    operationResult.SetExtension(
                                        nameof(isEditedByOnAudiCollection),
                                        isEditedByOnAudiCollection);

                                    return Query.DummyUser;
                                });
                    })
                .ExecuteRequestAsync(
                    """
                    query {
                        user {
                            name
                            tags {
                                value
                                name
                                audit {
                                    editedBy
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Select_Should_ReturnAllSelections_When_BufferMustGrowBeyondDoubleRemainingSpace()
    {
        // arrange
        var selectionCount = 0;
        var firstSelections = string.Join(" ", Enumerable.Range(0, 14).Select(i => $"a{i}: audit {{ editedBy }}"));
        var secondSelections = string.Join(" ", Enumerable.Range(0, 5).Select(i => $"a{i}: audit {{ editedBy }}"));
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(
                    c =>
                    {
                        c.Name("Query");
                        c.Field("user")
                            .Resolve(
                                ctx =>
                                {
                                    selectionCount = ctx.Select("tags").Select("audit").Count;
                                    return Query.DummyUser;
                                });
                    })
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync(
            $"{{ user {{ first: tags {{ {firstSelections} }} second: tags {{ {secondSelections} }} }} }}",
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(19, selectionCount);
    }

    [Fact]
    public async Task Select_Category_Level_2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(
                    c =>
                    {
                        c.Name("Query");
                        c.Field("user")
                            .Resolve(
                                ctx =>
                                {
                                    ((IMiddlewareContext)ctx).OperationResult.SetExtension(
                                        "isSelected",
                                        ctx.Select("category").Select("next").IsSelected("name"));
                                    return Query.DummyUser;
                                });
                    })
                .ExecuteRequestAsync(
                    """
                    query {
                        user {
                            name
                            category {
                                next {
                                    next {
                                        name
                                    }
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Pattern_Lists()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        user_Attribute_List {
                            email
                            tags {
                                name
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Pattern_Root_Lists()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query {
                        books {
                            author { name }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task IsSelected_Pattern_On_NonQueryType_Should_Build_Schema()
    {
        // Arrange & Act - should not throw KeyNotFoundException
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryWithNestedIsSelected>()
                .ExecuteRequestAsync(
                    """
                    query {
                        metrics {
                            latency {
                                dataset {
                                    p50
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchMarkdownSnapshot();
    }

    public class Query
    {
        public static User DummyUser { get; } =
            new()
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };

        public User GetUser_Attribute_1([IsSelected("email")] bool isSelected, IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Attribute_2([IsSelected("email", "password")] bool isSelected, IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Attribute_3(
            [IsSelected("email", "password", "phoneNumber")]
            bool isSelected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Attribute_4(
            [IsSelected("email", "password", "phoneNumber", "address")]
            bool isSelected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Attribute_5(
            [IsSelected("email category { next { name } }")]
            bool isSelected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Attribute_6(
            [IsSelected("email category { ... on Category { next { name } } }")]
            bool isSelected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Context_1(IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", context.IsSelected("email"));
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Context_2(IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension(
                "isSelected",
                context.IsSelected("email", "password"));
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Context_3(IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension(
                "isSelected",
                context.IsSelected("email", "password", "phoneNumber"));
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Context_4(IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension(
                "isSelected",
                context.IsSelected(new HashSet<string>
                {
                    "email", "password", "phoneNumber", "address"
                }));
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_Attribute_List(
            [IsSelected("tags { name }")]
            bool isSelected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public List<Book> GetBooks(
            [IsSelected("author")]
            bool isSelected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return [];
        }
    }

    public class BrokenQuery
    {
        public static User DummyUser { get; } =
            new()
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };

        public User GetUser_1(
            [IsSelected("email category { next { bar } }")]
            bool isSelected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }

        public User GetUser_2(
            [IsSelected("email category { ... on String { next { name } } }")]
            bool isSelected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isSelected);
            return new User
            {
                Name = "a",
                Email = "b",
                Password = "c",
                PhoneNumber = "d",
                Address = "e",
                City = "f"
            };
        }
    }

    public class User
    {
        public required string Name { get; set; }

        public required string Email { get; set; }

        public required string Password { get; set; }

        public required string PhoneNumber { get; set; }

        public required string Address { get; set; }

        public required string City { get; set; }

        public Category? Category { get; set; }
        public List<UserTag>? Tags { get; set; }
    }

    public class Category
    {
        public required string Name { get; set; }

        public required Category Next { get; set; }
    }

    public class UserTag
    {
        public required string Name { get; set; }
        public int Value { get; set; }
        public required Audit Audit { get; set; }
    }

    public class Audit
    {
        public required string EditedBy { get; set; }
        public required string EditedAt { get; set; }
    }

    public record Book(string Title, Author Author);

    public record Author(string Name);

    public sealed record MetricsInnerData(double P50, double P95);

    public sealed record MetricsOuterGraph(List<MetricsInnerData> Dataset);

    public class MetricsType
    {
        public MetricsOuterGraph? GetLatency(
            [IsSelected("dataset { p50 }")] bool isP50Selected,
            IResolverContext context)
        {
            ((IMiddlewareContext)context).OperationResult.SetExtension("isSelected", isP50Selected);
            return null;
        }
    }

    public class QueryWithNestedIsSelected
    {
        public MetricsType GetMetrics() => new();
    }
}
