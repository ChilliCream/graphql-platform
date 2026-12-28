using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Execution;
using HotChocolate.Internal;
using HotChocolate.Resolvers;
using HotChocolate.Tests;
using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types.Pagination;

public sealed class IntegrationTests
{
    [Fact]
    public async Task Simple_StringList_Schema()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        executor.Schema.MatchSnapshot();
    }

    [Fact]
    public async Task IncludeNodesField_False()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .ModifyPagingOptions(o => o.IncludeNodesField = false)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        executor.Schema.MatchSnapshot();
    }

    [Fact]
    public async Task Attribute_Simple_StringList_Schema()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        executor.Schema.MatchSnapshot();
    }

    [Fact]
    public async Task Simple_StringList_Default_Items()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task No_Boundaries_Set()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .ModifyPagingOptions(o => o.RequirePagingBoundaries = true)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task First_Value_Not_Set()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .ModifyPagingOptions(o =>
                {
                    o.RequirePagingBoundaries = true;
                    o.AllowBackwardPagination = false;
                })
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters {
                        nodes
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Attribute_Simple_StringList_Default_Items()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Simple_StringList_First_2()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters(first: 2) {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task MinPageSizeReached_First()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters(first: -1) {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task MaxPageSizeReached_First()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .ModifyPagingOptions(o => o.MaxPageSize = 2)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters(first: 3) {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task MinPageSizeReached_Last()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters(last: -1) {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task MaxPageSizeReached_Last()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .ModifyPagingOptions(o => o.MaxPageSize = 2)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters(last: 3) {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Attribute_Simple_StringList_First_2()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters(first: 2) {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Simple_StringList_First_2_After()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters(first: 2, after: "MQ==") {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Attribute_Simple_StringList_First_2_After()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters(first: 2, after: "MQ==") {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Simple_StringList_Global_DefaultItem_2()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .ModifyPagingOptions(o => o.DefaultPageSize = 2)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Attribute_Simple_StringList_Global_DefaultItem_2()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .ModifyPagingOptions(o => o.DefaultPageSize = 2)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    letters {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Schema_Type_Is_Explicitly_Specified()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    explicitType(first: 2) {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Attribute_Schema_Type_Is_Explicitly_Specified()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    explicitType(first: 2) {
                        edges {
                            node
                            cursor
                        }
                        nodes
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Nested_List_With_Field_Settings()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    nestedObjectList {
                        edges {
                            node {
                                bar
                            }
                            cursor
                        }
                        nodes {
                            bar
                        }
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                        totalCount
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Executable_With_Field_Settings()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<ExecutableQueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                  fooExecutable {
                      edges {
                          node {
                              bar
                          }
                          cursor
                      }
                      nodes {
                          bar
                      }
                      pageInfo {
                          hasNextPage
                          hasPreviousPage
                          startCursor
                          endCursor
                      }
                      totalCount
                  }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Attribute_Nested_List_With_Field_Settings()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    nestedObjectList {
                        edges {
                            node {
                                bar
                            }
                            cursor
                        }
                        nodes {
                            bar
                        }
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                        totalCount
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Nested_List_With_Field_Settings_Skip_2()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    nestedObjectList(first: 2) {
                        edges {
                            node {
                                bar
                            }
                            cursor
                        }
                        nodes {
                            bar
                        }
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                        totalCount
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Attribute_Nested_List_With_Field_Settings_Skip_2()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    nestedObjectList(first: 2) {
                        edges {
                            node {
                                bar
                            }
                            cursor
                        }
                        nodes {
                            bar
                        }
                        pageInfo {
                            hasNextPage
                            hasPreviousPage
                            startCursor
                            endCursor
                        }
                        totalCount
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task ExtendedTypeRef_Default_Items()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    extendedTypeRef {
                        nodes
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task ExtendedTypeRefNested_Default_Items()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    extendedTypeRefNested {
                        nodes
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Interface_With_Paging_Field()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .AddInterfaceType<ISome>(d => d
                    .Field(t => t.ExplicitType())
                    .UsePaging())
                .ModifyOptions(o =>
                {
                    o.RemoveUnreachableTypes = false;
                    o.StrictValidation = false;
                })
                .Services
                .BuildServiceProvider()
                .GetSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Attribute_Interface_With_Paging_Field()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .AddInterfaceType<ISome2>()
                .ModifyOptions(o =>
                {
                    o.RemoveUnreachableTypes = false;
                    o.StrictValidation = false;
                })
                .Services
                .BuildServiceProvider()
                .GetSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Deactivate_BackwardPagination()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .ModifyPagingOptions(o => o.AllowBackwardPagination = false)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        executor.Schema.MatchSnapshot();
    }

    [Fact]
    public async Task Deactivate_BackwardPagination_Interface()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryAttr>()
                .ModifyPagingOptions(o => o.AllowBackwardPagination = false)
                .AddInterfaceType<ISome>(d => d.Field(t => t.ExplicitType()).UsePaging())
                .Services
                .BuildServiceProvider()
                .GetSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Infer_ConnectionName_From_Field()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<InferConnectionNameFromFieldType>()
                .Services
                .BuildServiceProvider()
                .GetSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Explicit_ConnectionName()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<ExplicitConnectionName>()
                .Services
                .BuildServiceProvider()
                .GetSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Explicit_ConnectionName_With_NamingConvention()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddConvention<INamingConventions, ConnectionNamingConventions>()
                .AddQueryType<ExplicitConnectionName>()
                .Services
                .BuildServiceProvider()
                .GetSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Infer_ConnectionName_From_NodeType_With_NamingConvention()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddConvention<INamingConventions, ConnectionNamingConventions>()
                .AddQueryType<InferConnectionNameFromNodeType>()
                .Services
                .BuildServiceProvider()
                .GetSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task ConnectionName_Inference_Does_Not_Leak_Between_Types_With_Same_Field_Name()
    {
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Issue4790Query>()
            .AddType<Issue4790FooType>()
            .AddType<Issue4790BarType>()
            .BuildSchemaAsync();

        var schemaText = schema.ToString();

        Assert.Matches(
            @"type Issue4790Foo \{[\s\S]*bazzes\([^)]*\): BazzesConnection",
            schemaText);
        Assert.Matches(
            @"type Issue4790Bar \{[\s\S]*bazzes\([^)]*\): Issue4790BazzSummaryConnection",
            schemaText);
        Assert.Matches(
            @"type Issue4790Bar \{[\s\S]*bazzSummaries\([^)]*\): BazzSummariesConnection",
            schemaText);
    }

    [Fact]
    public async Task SelectProviderByName()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<ProviderByName>()
                .AddCursorPagingProvider<DummyProvider>(providerName: "Abc")
                .ModifyPagingOptions(o => o.InferConnectionNameFromField = false)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    abc {
                        nodes
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task SelectDefaultProvider()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<ProviderByName>()
                .AddCursorPagingProvider<DummyProvider>()
                .AddCursorPagingProvider<Dummy2Provider>(defaultProvider: true)
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        await executor
            .ExecuteAsync(
                """
                {
                    abc {
                        nodes
                    }
                }
                """,
                TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Ensure_That_Explicit_Backward_Paging_Fields_Work()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<BackwardQuery>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Ensure_That_Explicit_Backward_Paging_Fields_Work_Execute()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<BackwardQuery>()
            .ExecuteRequestAsync(
                "{ foos { nodes } }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task TotalCountWithCustomConnection()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<CustomConnectionQuery>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query =
            """
            {
                foos {
                    totalCount
                }
            }
            """;

        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task Invalid_After_Index_Cursor()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var result = await executor.ExecuteAsync(
            """
            {
              letters(first: 2 after: "INVALID") {
                  edges {
                      cursor
                  }
              }
            }
            """,
            TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Invalid_EmptyString_After_Index_Cursor()
    {
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .Services.BuildServiceProvider()
            .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var result = await executor.ExecuteAsync(
            """
            {
              letters(first: 2 after: "") {
                  edges {
                      cursor
                  }
              }
            }
            """
,
            TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Invalid_Before_Index_Cursor()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var result = await executor.ExecuteAsync(
            """
            {
              letters(first: 2 before: "INVALID") {
                  edges {
                      cursor
                  }
              }
            }
            """,
            TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Invalid_EmptyString_Before_Index_Cursor()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var result = await executor.ExecuteAsync(
            """
            {
              letters(first: 2 before: "") {
                  edges {
                      cursor
                  }
              }
            }
            """,
            TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Theory]
    [InlineData("after")]
    [InlineData("before")]
    public async Task Connection_Should_ReportFirst32CursorCharacters_When_InvalidCursorIsLonger(
        string argument)
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryType>()
                .Services
                .BuildServiceProvider()
                .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    $$"""
                    query($cursor: String) {
                      letters(first: 2 {{argument}}: $cursor) {
                        __typename
                      }
                    }
                    """)
                .SetVariableValues(
                    new Dictionary<string, object?> { ["cursor"] = new string('!', 1_000) })
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        var error = Assert.Single(result.ExpectOperationResult().Errors);
        Assert.Equal("HC0078", error.Code);
        Assert.Equal(new string('!', 32) + "...", error.Extensions!["cursor"]);
    }

    [Fact]
    public async Task Simple_EnumerableValueType_ReturnsError()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryEnumerableValueType>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        const string query = "{ test { nodes } }";

        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);
        var errors = result.ExpectOperationResult().Errors;

        // assert
        Assert.NotNull(errors);
        var error = Assert.Single(errors);
        Assert.Equal("Cannot handle the specified data source.", error.Message);
    }

    public class QueryType : ObjectType<Query>
    {
        protected override void Configure(IObjectTypeDescriptor<Query> descriptor)
        {
            descriptor
                .Field(t => t.Letters)
                .UsePaging();

            descriptor
                .Field("explicitType")
                .ResolveWith<Query>(t => t.Letters)
                .UsePaging<NonNullType<StringType>>();

            descriptor
                .Field(t => t.Foos())
                .Name("nestedObjectList")
                .UsePaging(
                    options: new PagingOptions
                    {
                        MaxPageSize = 2,
                        IncludeTotalCount = true
                    });

            descriptor
                .Field("extendedTypeRef")
                .Resolve(_ => new List<string>(["one", "two"]))
                .UsePaging();

            descriptor
                .Field("extendedTypeRefNested")
                .Resolve(_ => new List<List<string>>([["one", "two"]]))
                .UsePaging();
        }
    }

    public class ExecutableQueryType : ObjectType<ExecutableQuery>
    {
        protected override void Configure(IObjectTypeDescriptor<ExecutableQuery> descriptor)
        {
            descriptor
                .Field(t => t.FoosExecutable())
                .Name("fooExecutable")
                .UsePaging(
                    options: new PagingOptions
                    {
                        MaxPageSize = 2,
                        IncludeTotalCount = true
                    });
        }
    }

    public class Query
    {
        public string[] Letters =>
        [
            "a",
            "b",
            "c",
            "d",
            "e",
            "f",
            "g",
            "h",
            "i",
            "j",
            "k",
            "l"
        ];

        public List<List<Foo>> Foos() =>
        [
            [new() { Bar = "a" }],
            [new() { Bar = "b" }, new() { Bar = "c" }],
            [new() { Bar = "d" }],
            [new() { Bar = "e" }],
            [new() { Bar = "f" }]
        ];
    }

    public class ExecutableQuery
    {
        public IExecutable<Foo> FoosExecutable()
            => Executable.From(
                new List<Foo>
                {
                    new() { Bar = "a" },
                    new() { Bar = "b" },
                    new() { Bar = "c" } ,
                    new() { Bar = "d" },
                    new() { Bar = "e" },
                    new() { Bar = "f" }
                }.AsQueryable());
    }

    public class Foo
    {
        public string Bar { get; set; } = null!;
    }

    public class QueryAttr
    {
        [UsePaging]
        public string[] Letters =>
        [
            "a",
            "b",
            "c",
            "d",
            "e",
            "f",
            "g",
            "h",
            "i",
            "j",
            "k",
            "l"
        ];

        [UsePaging(typeof(NonNullType<StringType>))]
        public string[] ExplicitType => Letters;

        [GraphQLName("nestedObjectList")]
        [UsePaging(
            MaxPageSize = 2,
            IncludeTotalCount = true)]
        public List<List<Foo>> Foos() =>
        [
            [new() { Bar = "a" }],
            [new() { Bar = "b" }, new() { Bar = "c" }],
            [new() { Bar = "d" }],
            [new() { Bar = "e" }],
            [new() { Bar = "f" }]
        ];
    }

    public interface ISome
    {
        string[] ExplicitType();
    }

    public interface ISome2
    {
        [UsePaging(typeof(NonNullType<StringType>))]
        string[] ExplicitType();
    }

    public class InferConnectionNameFromFieldType : ObjectType<InferConnectionNameFromField>
    {
        protected override void Configure(
            IObjectTypeDescriptor<InferConnectionNameFromField> descriptor)
        {
            descriptor
                .Field(t => t.Names())
                .UsePaging(options: new() { InferConnectionNameFromField = true });
        }
    }

    public class InferConnectionNameFromField
    {
        public string[] Names() => ["a", "b"];
    }

    public class InferConnectionNameFromNodeType
    {
        [UsePaging(InferConnectionNameFromField = false)]
        public string[] Names() => ["a", "b"];
    }

    public class ExplicitConnectionName
    {
        [UsePaging(ConnectionName = "Connection1")]
        public string[] Abc => throw new NotImplementedException();

        [UsePaging(ConnectionName = "Connection2")]
        public string[] Def => throw new NotImplementedException();

        [UsePaging]
        public string[] Ghi => throw new NotImplementedException();
    }

    public class Issue4790Query
    {
        public Issue4790Foo Foo() => new();

        public Issue4790Bar Bar() => new();
    }

    public class Issue4790FooType : ObjectType<Issue4790Foo>
    {
        protected override void Configure(IObjectTypeDescriptor<Issue4790Foo> descriptor)
        {
            descriptor.Name("Issue4790Foo");
            descriptor.Field("bazzes")
                .UsePaging<ObjectType<Issue4790Bazz>>()
                .Resolve(_ => new[] { new Issue4790Bazz(), new Issue4790Bazz() }.AsQueryable());
        }
    }

    public class Issue4790BarType : ObjectType<Issue4790Bar>
    {
        protected override void Configure(IObjectTypeDescriptor<Issue4790Bar> descriptor)
        {
            descriptor.Name("Issue4790Bar");
            descriptor.Field("bazzes")
                .UsePaging<ObjectType<Issue4790BazzSummary>>()
                .Resolve(
                    _ => new[] { new Issue4790BazzSummary(), new Issue4790BazzSummary() }.AsQueryable());

            descriptor.Field("bazzSummaries")
                .UsePaging<ObjectType<Issue4790BazzSummary>>()
                .Resolve(
                    _ => new[] { new Issue4790BazzSummary(), new Issue4790BazzSummary() }.AsQueryable());
        }
    }

    public class Issue4790Foo;

    public class Issue4790Bar;

    public class Issue4790Bazz
    {
        public string? Field1 { get; set; }

        public string? ExpensiveField2 { get; set; }
    }

    public class Issue4790BazzSummary
    {
        public string? Field1 { get; set; }
    }

    public class ProviderByName
    {
        [UsePaging(ProviderName = "Abc")]
        public string[] Abc => [];
    }

    public class DummyProvider : CursorPagingProvider
    {
        public override bool CanHandle(IExtendedType source) => false;

        protected override CursorPagingHandler CreateHandler(
            IExtendedType source,
            PagingOptions options)
            => new DummyHandler(options);
    }

    public class DummyHandler : CursorPagingHandler
    {
        public DummyHandler(PagingOptions options) : base(options)
        {
        }

        protected override ValueTask<Connection> SliceAsync(
            IResolverContext context,
            object source,
            CursorPagingArguments arguments)
            => new(new Connection(
                [new Edge<string>("a", "b")],
                new ConnectionPageInfo(false, false, null, null), 1));
    }

    public class Dummy2Provider : CursorPagingProvider
    {
        public override bool CanHandle(IExtendedType source) => false;

        protected override CursorPagingHandler CreateHandler(
            IExtendedType source,
            PagingOptions options)
            => new Dummy2Handler(options);
    }

    public class Dummy2Handler(PagingOptions options) : CursorPagingHandler(options)
    {
        protected override ValueTask<Connection> SliceAsync(
            IResolverContext context,
            object source,
            CursorPagingArguments arguments)
            => new(new Connection(
                [new Edge<string>("d", "e")],
                new ConnectionPageInfo(false, false, null, null), 1));
    }

    public class BackwardQuery
    {
        [UsePaging(AllowBackwardPagination = false)]
        public Connection<string> GetFoos(int? first, string? after)
            => new Connection<string>(
                [new Edge<string>("abc", "def")],
                new ConnectionPageInfo(false, false, null, null), 1);
    }

    public class CustomConnectionQuery
    {
        [UsePaging(IncludeTotalCount = true)]
        public Connection<string> GetFoos(int? first, string? after)
            => new Connection<string>(
                [new Edge<string>("abc", "def"), new Edge<string>("abc", "def")],
                new ConnectionPageInfo(false, false, null, null), 2);
    }

    public class QueryEnumerableValueType
    {
        [UsePaging]
        public ImmutableArray<int> Test()
        {
            return [];
        }
    }

    private sealed class ConnectionNamingConventions : DefaultNamingConventions
    {
        public override string GetTypeName(string originalTypeName, TypeKind kind)
        {
            var name = base.GetTypeName(originalTypeName, kind);

            return kind is TypeKind.Object
                &&
                (name.EndsWith("Connection", StringComparison.Ordinal)
                    || name.EndsWith("Edge", StringComparison.Ordinal))
                ? name + "Named"
                : name;
        }
    }
}
