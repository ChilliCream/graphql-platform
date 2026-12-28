using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Fusion.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.PersistedOperations;
using HotChocolate.Text.Json;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;
using OperationRequest = HotChocolate.Transport.OperationRequest;

namespace HotChocolate.Fusion;

public sealed class InaccessibleTests : FusionTestBase
{
    [Fact]
    public async Task Inaccessible_Fields_Cannot_Be_Queried_Via_Introspection()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "Author") {
                fields {
                  name
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Fields_Can_Be_Used_As_Requirements()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              bookById(id: 1) {
                author {
                  name
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Fields_Cannot_Be_Queried()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              bookById(id: 1) {
                author {
                  id
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Field_With_Inaccessible_Argument_Can_Be_Queried()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              inaccessibleText
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Field_With_Inaccessible_Argument_Cannot_Be_Passed_In()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              inaccessibleText(text: "foo")
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Enum_With_Inaccessible_Value_When_Accessible_Value_Is_Used()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              enumField(value: ITEM2)
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Enum_With_Inaccessible_Value_When_Inaccessible_Value_Is_Used()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              enumField(value: ITEM1)
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Input_With_Inaccessible_Field_When_Accessible_Field_Is_Passed()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              shareable(input: { a: "Hello" })
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Input_With_Inaccessible_Field_When_Inaccessible_Field_Is_Not_Passed()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              shareable(input: { b: "Hello" })
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Object_Type_Cannot_Be_Queried_Via_Introspection()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "InternalMetadata") {
                name
                kind
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Object_Type_Cannot_Be_Queried()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              metadata {
                version
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    // TODO: Re-enable interface tests once structural issue is resolved
    // (inaccessible interface with inaccessible implementation causes schema validation error)
    // [Fact]
    // public async Task Inaccessible_Interface_Type_Cannot_Be_Queried_Via_Introspection()
    // {
    //     // arrange
    //     using var server1 = CreateSourceSchema(
    //         "a",
    //         b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());
    //
    //     using var server2 = CreateSourceSchema(
    //         "b",
    //         b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());
    //
    //     using var gateway = await CreateCompositeSchemaAsync(
    //     [
    //         ("a", server1),
    //         ("b", server2)
    //     ]);
    //
    //     // act
    //     using var client = GraphQLHttpClient.Create(gateway.CreateClient());
    //
    //     var request = new OperationRequest(
    //         """
    //         {
    //           __type(name: "InternalNode") {
    //             name
    //             kind
    //           }
    //         }
    //         """);
    //
    //     using var result = await client.PostAsync(
    //         request,
    //         new Uri("http://localhost:5000/graphql"));
    //
    //     // assert
    //     await MatchSnapshotAsync(gateway, request, result);
    // }
    //
    // [Fact]
    // public async Task Inaccessible_Interface_Type_Cannot_Be_Used_In_Query()
    // {
    //     // arrange
    //     using var server1 = CreateSourceSchema(
    //         "a",
    //         b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());
    //
    //     using var server2 = CreateSourceSchema(
    //         "b",
    //         b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());
    //
    //     using var gateway = await CreateCompositeSchemaAsync(
    //     [
    //         ("a", server1),
    //         ("b", server2)
    //     ]);
    //
    //     // act
    //     using var client = GraphQLHttpClient.Create(gateway.CreateClient());
    //
    //     var request = new OperationRequest(
    //         """
    //         {
    //           internalNode {
    //             internalId
    //           }
    //         }
    //         """);
    //
    //     using var result = await client.PostAsync(
    //         request,
    //         new Uri("http://localhost:5000/graphql"));
    //
    //     // assert
    //     await MatchSnapshotAsync(gateway, request, result);
    // }

    // TODO: Re-enable union tests once union type definition is fixed
    // [Fact]
    // public async Task Inaccessible_Union_Type_Cannot_Be_Queried_Via_Introspection()
    // {
    //     // arrange
    //     using var server1 = CreateSourceSchema(
    //         "a",
    //         b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());
    //
    //     using var server2 = CreateSourceSchema(
    //         "b",
    //         b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());
    //
    //     using var gateway = await CreateCompositeSchemaAsync(
    //     [
    //         ("a", server1),
    //         ("b", server2)
    //     ]);
    //
    //     // act
    //     using var client = GraphQLHttpClient.Create(gateway.CreateClient());
    //
    //     var request = new OperationRequest(
    //         """
    //         {
    //           __type(name: "InternalResult") {
    //             name
    //             kind
    //           }
    //         }
    //         """);
    //
    //     using var result = await client.PostAsync(
    //         request,
    //         new Uri("http://localhost:5000/graphql"));
    //
    //     // assert
    //     await MatchSnapshotAsync(gateway, request, result);
    // }
    //
    // [Fact]
    // public async Task Inaccessible_Union_Type_Cannot_Be_Queried()
    // {
    //     // arrange
    //     using var server1 = CreateSourceSchema(
    //         "a",
    //         b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());
    //
    //     using var server2 = CreateSourceSchema(
    //         "b",
    //         b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());
    //
    //     using var gateway = await CreateCompositeSchemaAsync(
    //     [
    //         ("a", server1),
    //         ("b", server2)
    //     ]);
    //
    //     // act
    //     using var client = GraphQLHttpClient.Create(gateway.CreateClient());
    //
    //     var request = new OperationRequest(
    //         """
    //         {
    //           internalResult {
    //             __typename
    //           }
    //         }
    //         """);
    //
    //     using var result = await client.PostAsync(
    //         request,
    //         new Uri("http://localhost:5000/graphql"));
    //
    //     // assert
    //     await MatchSnapshotAsync(gateway, request, result);
    // }

    [Fact]
    public async Task Inaccessible_Scalar_Type_Cannot_Be_Queried_Via_Introspection()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>()
                  .AddType<InaccessibleTypes.SourceSchema1.InternalScalarType>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "InternalScalar") {
                name
                kind
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Enum_Type_Cannot_Be_Queried_Via_Introspection()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "InternalStatus") {
                name
                kind
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Enum_Type_Cannot_Be_Used()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              statusField(status: ACTIVE)
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Input_Object_Type_Cannot_Be_Queried_Via_Introspection()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "InternalFilter") {
                name
                kind
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Input_Object_Type_Cannot_Be_Used()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleTypes.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              filterData(filter: { includeInternal: true })
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Argument_Not_In_Field_Introspection()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "Query") {
                fields {
                  name
                  args {
                    name
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Enum_Value_Not_In_Enum_Introspection()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "SomeEnum") {
                enumValues {
                  name
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Inaccessible_Input_Field_Not_In_Input_Object_Introspection()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleField.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleField.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "SomeInput") {
                inputFields {
                  name
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Fields_Should_BeInQueryIntrospection_When_MarkedInaccessibleAndGoiIsEnabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: true,
            enableGlobalObjectIdentification: true);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "Query") {
                fields {
                  name
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Fields_Should_NotBeInQueryIntrospection_When_MarkedInaccessibleAndGoiIsDisabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: true,
            enableGlobalObjectIdentification: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "Query") {
                fields {
                  name
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Should_BeSelectable_When_MarkedInaccessibleAndGoiIsEnabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: true,
            enableGlobalObjectIdentification: true);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              node(id: "UmV2aWV3OjE=") {
                __typename
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await AssertAndMatchSnapshotAsync(
            gateway,
            request,
            result,
            results =>
            {
                var response = Assert.Single(results);
                Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
                Assert.Equal(
                    """
                    {"node":{"__typename":"Review"}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Node_Field_Should_BeRejectedAsUnknownField_When_MarkedInaccessibleAndGoiIsDisabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: true,
            enableGlobalObjectIdentification: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              node(id: "UmV2aWV3OjE=") {
                __typename
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Entities_Should_StillResolveAcrossSourceSchemas_When_NodeFieldIsMarkedInaccessibleAndGoiIsEnabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: true,
            enableGlobalObjectIdentification: true);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              reviews {
                body
                stars
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await AssertAndMatchSnapshotAsync(
            gateway,
            request,
            result,
            results =>
            {
                var response = Assert.Single(results);
                Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
                Assert.Equal(
                    """
                    {"reviews":[{"body":"A great read","stars":5},{"body":"Could not put it down","stars":4}]}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Entities_Should_StillResolveAcrossSourceSchemas_When_NodeFieldIsMarkedInaccessibleAndGoiIsDisabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: true,
            enableGlobalObjectIdentification: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              reviews {
                body
                stars
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await AssertAndMatchSnapshotAsync(
            gateway,
            request,
            result,
            results =>
            {
                var response = Assert.Single(results);
                Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
                Assert.Equal(
                    """
                    {"reviews":[{"body":"A great read","stars":5},{"body":"Could not put it down","stars":4}]}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Node_Fields_Should_BeInQueryIntrospection_When_NotMarkedInaccessible()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(applyInaccessibleToNodeFields: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              __type(name: "Query") {
                fields {
                  name
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Published_Schema_Should_NotHaveNodeField_When_NodeFieldIsMarkedInaccessibleAndGoiIsDisabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: true,
            enableGlobalObjectIdentification: false);

        // act
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(
            "http://localhost:5000/graphql/schema",
            TestContext.Current.CancellationToken);
        var sdl = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.False(HasQueryField(sdl, "node"));
        Assert.False(HasQueryField(sdl, "nodes"));
        sdl.MatchSnapshot(extension: ".graphql");
    }

    [Fact]
    public async Task Published_Schema_Should_HaveNodeField_When_NodeFieldIsMarkedInaccessibleAndGoiIsEnabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: true,
            enableGlobalObjectIdentification: true);

        // act
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(
            "http://localhost:5000/graphql/schema",
            TestContext.Current.CancellationToken);
        var sdl = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.True(HasQueryField(sdl, "node"));
        Assert.False(HasQueryField(sdl, "nodes"));
        sdl.MatchSnapshot(extension: ".graphql");
    }

    [Fact]
    public async Task Published_Schema_Should_HaveNodeField_When_NodeFieldIsNotMarkedInaccessibleAndGoiIsEnabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: false,
            enableGlobalObjectIdentification: true);

        // act
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(
            "http://localhost:5000/graphql/schema",
            TestContext.Current.CancellationToken);
        var sdl = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.True(HasQueryField(sdl, "node"));
        sdl.MatchSnapshot(extension: ".graphql");
    }

    [Fact]
    public async Task Published_Schema_Should_HaveNodeField_When_NodeFieldIsNotMarkedInaccessibleAndGoiIsDisabled()
    {
        // arrange
        using var gateway = await CreateInaccessibleNodeFieldGatewayAsync(
            applyInaccessibleToNodeFields: false,
            enableGlobalObjectIdentification: false);

        // act
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(
            "http://localhost:5000/graphql/schema",
            TestContext.Current.CancellationToken);
        var sdl = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.True(HasQueryField(sdl, "node"));
        sdl.MatchSnapshot(extension: ".graphql");
    }

    [Fact]
    public async Task Entities_Should_Resolve_When_InaccessibleLookupHasInvalidMergedArgument()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<InaccessibleLookupArgument.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<InaccessibleLookupArgument.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        var manager = gateway.Services.GetRequiredService<FusionRequestExecutorManager>();
        var executor = await manager.GetExecutorAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        var argument = ((FusionSchemaDefinition)executor.Schema).QueryType.Fields
            .GetField("productById", allowInaccessibleFields: true)
            .Arguments
            .GetField("id", allowInaccessibleFields: true);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              products {
                name
                stock
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("Int!", argument.Type.Print());
        Assert.Null(argument.DefaultValue);
        Assert.True(argument.IsDeprecated);
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_FetchRequirement_When_RequirePathStartsWithInaccessibleObjectField()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<RequireThroughInaccessibleObject.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<RequireThroughInaccessibleObject.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              items {
                id
                label
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_FetchRequirement_When_InaccessibleObjectFieldIsFirstOfTwoLevels()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<RequireThroughTwoLevels.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<RequireThroughTwoLevels.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              items {
                id
                label
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_FetchRequirement_When_InaccessibleFieldIsInterfaceTypeWithTypedPath()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b
                .AddQueryType<RequireThroughInaccessibleInterface.SourceSchema1.Query>()
                .AddType<RequireThroughInaccessibleInterface.SourceSchema1.IPerson>()
                .AddType<RequireThroughInaccessibleInterface.SourceSchema1.Customer>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b
                .AddQueryType<RequireThroughInaccessibleInterface.SourceSchema2.Query>()
                .AddType<RequireThroughInaccessibleInterface.SourceSchema2.ItemType>()
                .AddType<RequireThroughInaccessibleInterface.SourceSchema2.IPerson>()
                .AddType<RequireThroughInaccessibleInterface.SourceSchema2.Customer>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              items {
                id
                label
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_FetchRequirement_When_InaccessibleObjectFieldIsList()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<RequireThroughInaccessibleList.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<RequireThroughInaccessibleList.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              items {
                id
                label
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_FetchRequirement_When_RequiringFieldIsBelowMutationRootField()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b
                .AddQueryType<RequireThroughInaccessibleObject.SourceSchema1.Query>()
                .AddMutationType<RequireThroughInaccessibleObject.SourceSchema1.Mutation>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<RequireThroughInaccessibleObject.SourceSchema2.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            mutation {
              createItem {
                id
                label
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("direct", "{ items { info { name } } }")]
    [InlineData("inline-fragment", "{ items { ... on Item { info { name } } } }")]
    [InlineData("named-fragment", "{ items { ...F } } fragment F on Item { info { name } }")]
    [InlineData("scalar", "{ items { note } }")]
    [InlineData("hidden-type-field", "{ items { hidden { value } } }")]
    [InlineData("hidden-type-root-field", "{ hiddenRoot { value } }")]
    [InlineData("hidden-type-condition", "{ items { ... on Hidden { value } } }")]
    [InlineData("hidden-type-fragment", "{ items { ...H } } fragment H on Hidden { value }")]
    public async Task Execute_Should_RejectQuery_When_ClientSelectsInaccessibleMember(string name, string query)
    {
        // arrange
        using var c = CreateSourceSchema(
            "C",
            """
            type Query {
              items: [Item!]
              hiddenRoot: Hidden @inaccessible
            }

            type Item @key(fields: "id") {
              id: ID!
              info: Info @inaccessible
              note: String @inaccessible
              hidden: Hidden @inaccessible
              visible: Info
            }

            type Info {
              name: String
            }

            type Hidden @inaccessible {
              value: String
            }
            """);
        using var r = CreateSourceSchema(
            "R",
            """
            type Query {
              itemById(id: ID!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: ID!
              label(name: String @require(field: "info.name")): String
              noteLabel(note: String @require(field: "note")): String
              visibleLabel(name: String @require(field: "visible.name")): String
            }
            """);
        using var gateway = await CreateCompositeSchemaAsync([("C", c), ("R", r)]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(query);
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: name);
    }

    [Theory]
    [InlineData("direct", "{ items { info { name } } }")]
    [InlineData("inline-fragment", "{ items { ... on Item { info { name } } } }")]
    [InlineData("named-fragment", "{ items { ...F } } fragment F on Item { info { name } }")]
    [InlineData("root-field", "{ secret { name } }")]
    public async Task Execute_Should_RejectPersistedDocument_When_ValidationIsSkippedAndDocumentSelectsInaccessibleObjectField(
        string name,
        string query)
    {
        // arrange
        using var c = CreateSourceSchema(
            "C",
            """
            type Query {
              items: [Item!]
              secret: Info @inaccessible
            }

            type Item @key(fields: "id") {
              id: ID!
              info: Info @inaccessible
            }

            type Info {
              name: String
            }
            """);
        var storage = new SingleDocumentStorage(query);
        using var gateway = await CreateCompositeSchemaAsync(
            [("C", c)],
            configureGatewayBuilder: b => b
                .ConfigureSchemaServices((_, sc) => sc.AddSingleton<IOperationDocumentStorage>(storage))
                .ModifyRequestOptions(o => o.PersistedOperations.SkipPersistedDocumentValidation = true)
                .UsePersistedOperationPipeline());

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        using var result = await client.SendAsync(
            new GraphQLHttpRequest(new OperationRequest(id: "op1"), new Uri("http://localhost:5000/graphql"))
            {
                Method = GraphQLHttpMethod.Post
            },
            TestContext.Current.CancellationToken);

        // assert
        result.HttpResponseMessage.MatchSnapshot(postFix: name);
    }

    private static bool HasQueryField(string sdl, string fieldName)
    {
        var queryType = Utf8GraphQLParser.Parse(sdl).Definitions
            .OfType<ObjectTypeDefinitionNode>()
            .Single(t => t.Name.Value == "Query");

        return queryType.Fields.Any(f => f.Name.Value == fieldName);
    }

    private Task<Gateway> CreateInaccessibleNodeFieldGatewayAsync(
        bool applyInaccessibleToNodeFields,
        bool enableGlobalObjectIdentification = true)
    {
        var server1 = CreateSourceSchema(
            "a",
            b => b
                .AddQueryType<InaccessibleNodeField.SourceSchema1.Query>()
                .AddGlobalObjectIdentification(o => o.MarkNodeFieldAsLookup = true)
                .ModifyOptions(o => o.ApplyInaccessibleToNodeFields = applyInaccessibleToNodeFields));

        var server2 = CreateSourceSchema(
            "b",
            b => b
                .AddQueryType<InaccessibleNodeField.SourceSchema2.Query>()
                .AddType<InaccessibleNodeField.SourceSchema2.Review>()
                .AddGlobalObjectIdentification(o => o.MarkNodeFieldAsLookup = true)
                .ModifyOptions(o => o.ApplyInaccessibleToNodeFields = applyInaccessibleToNodeFields));

        return CreateCompositeSchemaAsync(
            [
                ("a", server1),
                ("b", server2)
            ],
            enableGlobalObjectIdentification: enableGlobalObjectIdentification);
    }

    private sealed class SingleDocumentStorage(string sourceText) : IOperationDocumentStorage
    {
        public ValueTask<IOperationDocument?> TryReadAsync(
            OperationDocumentId documentId,
            CancellationToken cancellationToken = default)
            => new(new OperationDocumentSourceText(sourceText));

        public ValueTask SaveAsync(
            OperationDocumentId documentId,
            IOperationDocument document,
            CancellationToken cancellationToken = default)
            => default;
    }

    public static class InaccessibleNodeField
    {
        public static class SourceSchema1
        {
            public class Query
            {
                public IEnumerable<Review> GetReviews()
                    => Review.s_all;
            }

            [Node]
            public record Review(int Id, string Body)
            {
                internal static readonly Review[] s_all =
                [
                    new Review(1, "A great read"),
                    new Review(2, "Could not put it down")
                ];

                public static Review? GetReview(int id)
                    => s_all.FirstOrDefault(r => r.Id == id);
            }
        }

        public static class SourceSchema2
        {
            public class Query
            {
                public string GetPublisher()
                    => "ChilliCream";
            }

            [Node]
            public record Review(int Id, int Stars)
            {
                internal static readonly Review[] s_all =
                [
                    new Review(1, 5),
                    new Review(2, 4)
                ];

                public static Review? GetReview(int id)
                    => s_all.FirstOrDefault(r => r.Id == id);
            }
        }
    }

    public static class InaccessibleField
    {
        public static class SourceSchema1
        {
            public record Book(int Id, string Title, Author Author);

            [EntityKey("id")]
            public record Author([property: Inaccessible] int Id);

            public class Query
            {
                private readonly OrderedDictionary<int, Book> _books =
                    new()
                    {
                        [1] = new Book(1, "C# in Depth", new Author(1)),
                        [2] = new Book(2, "The Lord of the Rings", new Author(2)),
                        [3] = new Book(3, "The Hobbit", new Author(2)),
                        [4] = new Book(4, "The Silmarillion", new Author(2))
                    };

                [Lookup]
                public Book? GetBookById(int id)
                    => _books[id];

                public string GetInaccessibleText(
                    [Inaccessible]
                    string text = "This is the default!")
                    => text;

                public IEnumerable<Book> GetBooks()
                    => _books.Values;
            }
        }

        public static class SourceSchema2
        {
            public record Author(int Id, string Name);

            public class Query
            {
                private readonly OrderedDictionary<int, Author> _authors = new()
                {
                    [1] = new Author(1, "Jon Skeet"),
                    [2] = new Author(2, "JRR Tolkien")
                };

                [Internal]
                [Lookup]
                public Author? GetAuthorById(int id)
                    => _authors[id];

                public SomeEnum GetEnumField(SomeEnum value)
                    => value;

                public string GetShareable(SomeInput input)
                    => $"A: {input.A}, B: {input.B}";
            }

            public enum SomeEnum
            {
                [Inaccessible] Item1,
                Item2
            }

            public record SomeInput(
                string A,
                [property: Inaccessible]
                [property: DefaultValue("ABC")]
                string B);
        }
    }

    public static class InaccessibleTypes
    {
        public static class SourceSchema1
        {
            [Inaccessible]
            public record InternalMetadata(string Version, string BuildNumber);

            // TODO: Re-add interface type once properly configured
            // [Inaccessible]
            // public interface InternalNode
            // {
            //     int InternalId { get; }
            // }
            //
            // // Implementation of InternalNode (also inaccessible so users can't query it)
            // [Inaccessible]
            // public record InternalNodeImpl(int InternalId) : InternalNode;

            // TODO: Re-add union type once properly configured
            // public record SuccessResult(string Message);
            //
            // public record ErrorResult(string Error);
            //
            // [Inaccessible]
            // [UnionType]
            // public abstract record InternalResult
            // {
            //     public sealed record Success(string Message) : InternalResult;
            //     public sealed record Error(string ErrorMessage) : InternalResult;
            // }

            [Inaccessible]
            public enum InternalStatus
            {
                Active,
                Inactive,
                Pending
            }

            [Inaccessible]
            public record InternalFilter(bool IncludeInternal);

            [Inaccessible]
            public class InternalScalarType : ScalarType
            {
                public InternalScalarType() : base("InternalScalar")
                {
                }

                public override Type RuntimeType
                    => typeof(string);

                public override ScalarSerializationType SerializationType
                    => ScalarSerializationType.String;

                protected override bool ApplySerializeAsToScalars => false;

                public override bool IsValueCompatible(IValueNode valueLiteral)
                    => valueLiteral is StringValueNode;

                public override object CoerceInputLiteral(IValueNode valueSyntax)
                    => ((StringValueNode)valueSyntax).Value;

                public override object CoerceInputValue(JsonElement inputValue, IFeatureProvider context)
                    => inputValue.GetString()!;

                public override void CoerceOutputValue(object runtimeValue, ResultElement resultValue)
                    => resultValue.SetStringValue(runtimeValue.ToString());

                public override IValueNode ValueToLiteral(object runtimeValue)
                    => new StringValueNode((string)runtimeValue);
            }

            public class Query
            {
                [Inaccessible]
                public InternalMetadata GetMetadata()
                    => new("1.0.0", "12345");

                // TODO: Re-add once interface type is properly configured
                // public InternalNode? GetInternalNode()
                //     => new InternalNodeImpl(123);

                // TODO: Re-add once union type is properly configured
                // public InternalResult GetInternalResult()
                //     => new InternalResult.Success("OK");

                public string GetStatusField([Inaccessible] InternalStatus status = InternalStatus.Active)
                    => status.ToString();

                public string GetFilterData([Inaccessible] InternalFilter? filter)
                    => $"IncludeInternal: {filter?.IncludeInternal}";
            }
        }

        public static class SourceSchema2
        {
            public class Query
            {
                public string GetDummy() => "dummy";
            }
        }
    }

    public static class InaccessibleLookupArgument
    {
        public static class SourceSchema1
        {
            public record Product(int Id, string Name);

            public class Query
            {
                private readonly OrderedDictionary<int, Product> _products = new()
                {
                    [1] = new Product(1, "Table"),
                    [2] = new Product(2, "Chair")
                };

                public IEnumerable<Product> GetProducts()
                    => _products.Values;

                [Lookup]
                [Inaccessible]
                [Shareable]
                public Product? GetProductById([GraphQLDeprecated("Use products.")] int? id)
                    => id is null ? null : _products[id.Value];
            }
        }

        public static class SourceSchema2
        {
            public record Product(int Id, int Stock);

            public class Query
            {
                private readonly OrderedDictionary<int, Product> _products = new()
                {
                    [1] = new Product(1, 25),
                    [2] = new Product(2, 0)
                };

                [Lookup]
                [Inaccessible]
                [Shareable]
                public Product? GetProductById(int id)
                    => _products[id];
            }
        }
    }

    public static class RequireThroughInaccessibleObject
    {
        public static class SourceSchema1
        {
            [EntityKey("id")]
            public record Item(int Id, [property: Inaccessible] Info Info);

            public record Info(string Name);

            public class Query
            {
                public IEnumerable<Item> GetItems()
                    => [new Item(1, new Info("Alpha")), new Item(2, new Info("Beta"))];
            }

            public class Mutation
            {
                public Item CreateItem()
                    => new(3, new Info("Gamma"));
            }
        }

        public static class SourceSchema2
        {
            [EntityKey("id")]
            public record Item(int Id)
            {
                public string GetLabel([Require("info.name")] string name)
                    => $"name:{name}";
            }

            public class Query
            {
                [Lookup]
                [Internal]
                public Item? GetItemById(int id)
                    => new(id);
            }
        }
    }

    public static class RequireThroughTwoLevels
    {
        public static class SourceSchema1
        {
            [EntityKey("id")]
            public record Item(int Id, [property: Inaccessible] Info Info);

            public record Info(Customer Customer);

            public record Customer(int Discount);

            public class Query
            {
                public IEnumerable<Item> GetItems()
                    => [new Item(1, new Info(new Customer(10))), new Item(2, new Info(new Customer(25)))];
            }
        }

        public static class SourceSchema2
        {
            [EntityKey("id")]
            public record Item(int Id)
            {
                public string GetLabel([Require("info.customer.discount")] int discount)
                    => $"discount:{discount}";
            }

            public class Query
            {
                [Lookup]
                [Internal]
                public Item? GetItemById(int id)
                    => new(id);
            }
        }
    }

    public static class RequireThroughInaccessibleInterface
    {
        public static class SourceSchema1
        {
            [InterfaceType("Person")]
            public interface IPerson
            {
                string Name { get; }
            }

            public sealed record Customer([property: Shareable] string Name, [property: Shareable] int Discount)
                : IPerson;

            [EntityKey("id")]
            public record Item(int Id, [property: Inaccessible] IPerson? Customer);

            public class Query
            {
                public IEnumerable<Item> GetItems()
                    =>
                    [
                        new Item(1, new Customer("Ada", 10)),
                        new Item(2, new Customer("Bob", 25))
                    ];
            }
        }

        public static class SourceSchema2
        {
            [InterfaceType("Person")]
            public interface IPerson
            {
                string Name { get; }
            }

            public sealed record Customer([property: Shareable] string Name, [property: Shareable] int Discount)
                : IPerson;

            [EntityKey("id")]
            public record Item(int Id)
            {
                public IPerson? Customer => null;

                public string GetLabel([Require("customer<Customer>.discount")] int? discount)
                    => $"discount:{discount}";
            }

            public sealed class ItemType : ObjectType<Item>
            {
                protected override void Configure(IObjectTypeDescriptor<Item> descriptor)
                {
                    descriptor.Field(i => i.Customer).Directive(External.Instance);
                }
            }

            public class Query
            {
                [Lookup]
                [Internal]
                public Item? GetItemById(int id)
                    => new(id);
            }
        }
    }

    public static class RequireThroughInaccessibleList
    {
        public static class SourceSchema1
        {
            [EntityKey("id")]
            public record Item(int Id, [property: Inaccessible] IReadOnlyList<Tag> Tags);

            public record Tag(string Name);

            public class Query
            {
                public IEnumerable<Item> GetItems()
                    =>
                    [
                        new Item(1, [new Tag("red"), new Tag("green")]),
                        new Item(2, [new Tag("blue")])
                    ];
            }
        }

        public static class SourceSchema2
        {
            [EntityKey("id")]
            public record Item(int Id)
            {
                public string GetLabel([Require("tags[name]")] IReadOnlyList<string> names)
                    => $"tags:{string.Join(",", names)}";
            }

            public class Query
            {
                [Lookup]
                [Internal]
                public Item? GetItemById(int id)
                    => new(id);
            }
        }
    }
}
