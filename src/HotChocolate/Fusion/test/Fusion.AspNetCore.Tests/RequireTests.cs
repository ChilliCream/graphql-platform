using System.Reflection;
using System.Text.Json;
using HotChocolate.Execution.Configuration;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Relay;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireTests : FusionTestBase
{
    [Fact]
    public async Task Requirement_On_Leaf_Field()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productById(id: ID!): Product @lookup @internal
            }

            type Product {
              id: ID!
              nullableField: String
            }
            """);

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<NullableLeafFieldRequirement.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              productById(id: "1") {
                fieldWithNullableRequirement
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
    public async Task Requirement_On_Nullable_Leaf_Field_Returning_Null()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productById(id: ID!): Product @lookup @internal
            }

            type Product {
              id: ID!
              nullableField: String @null
            }
            """);

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<NullableLeafFieldRequirement.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              productById(id: "1") {
                fieldWithNullableRequirement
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
    public async Task Requirement_On_Property_Within_Nullable_Object()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productById(id: ID!): Product @lookup @internal
            }

            type Product {
              id: ID!
              nullableObject: Wrapper
            }

            type Wrapper {
              field: String!
            }
            """);

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<NullableObjectFieldRequirement.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              productById(id: "1") {
                fieldWithNullableRequirement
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
    public async Task Requirement_On_Property_Within_Nullable_Object_Returning_Null()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productById(id: ID!): Product @lookup @internal
            }

            type Product {
              id: ID!
              nullableObject: Wrapper @null
            }

            type Wrapper {
              field: String!
            }
            """);

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<NullableObjectFieldRequirement.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              productById(id: "1") {
                fieldWithNullableRequirement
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
    public async Task Lookup_With_NonNull_Argument_Selecting_Nullable_Path_Returning_Null()
    {
        // arrange
        // The lookup argument is non-null, but its key selection resolves null
        // at runtime. The entity fetch must be skipped instead of sending an
        // invalid null variable to the source schema.
        var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productById(id: ID!): Product @lookup
            }

            type Product {
              id: ID!
              brand: Brand @null
            }

            type Brand {
              name: String!
            }
            """);

        var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              productByBrandName(brandName: String! @is(field: "brand.name")): Product @lookup @internal
            }

            type Product {
              fieldB: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              productById(id: "1") {
                fieldB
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
    public async Task Lookup_With_NonNull_Input_Field_Selecting_Nullable_Field_Returning_Null()
    {
        // arrange
        // The non-null input field of the lookup key cannot be satisfied by
        // the null value, so the entity fetch must be skipped instead of
        // sending an invalid input object to the source schema.
        var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productById(id: ID!): Product @lookup
            }

            type Product {
              id: ID!
              sku: String @null
            }
            """);

        var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              productByKey(key: ProductKeyInput! @is(field: "{ sku }")): Product @lookup @internal
            }

            type Product {
              fieldB: String
            }

            input ProductKeyInput {
              sku: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              productById(id: "1") {
                fieldB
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
    public async Task Require_With_NonNull_Input_Field_Selecting_Nullable_Field_Returning_Null()
    {
        // arrange
        // The non-null input field of the requirement cannot be satisfied by
        // the null value, so the entity fetch must be skipped instead of
        // sending an invalid input object to the source schema.
        var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productById(id: ID!): Product @lookup
            }

            type Product {
              id: ID!
              sku: String @null
            }
            """);

        var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              productById(id: ID!): Product @lookup @internal
            }

            type Product {
              id: ID!
              fieldB(key: ProductKeyInput! @require(field: "{ sku }")): String
            }

            input ProductKeyInput {
              sku: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              productById(id: "1") {
                fieldB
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
    [InlineData("1", "WithPromoCode")]
    [InlineData("2", "WithoutPromoCode")]
    public async Task Require_Should_InvokeResolverWithProjectedValue_When_ProjectionTargetIsNullable(
        string cartId,
        string postFix)
    {
        // arrange
        // The promotions schema extends Cart with a nullable promoCode that is null for cart 2.
        using var server1 = CreateSourceSchema(
            "cart",
            b => b.AddQueryType<CartWithPromoCodeRequirement.Query>());

        using var server2 = CreateSourceSchema(
            "promotions",
            b => b.AddQueryType<Promotions.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("cart", server1),
            ("promotions", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            $$"""
            {
              cartById(id: "{{cartId}}") {
                discountPercent
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix);
    }

    [Fact]
    public async Task Require_Object_In_A_List()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<BookCatalog.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<BookInventory.Query>());

        using var server3 = CreateSourceSchema(
            "c",
            b => b.AddQueryType<BookShipping.Query>());

        using var server4 = CreateSourceSchema(
            "d",
            b => b.AddQueryType<BookGenre.Query>()
                .AddType<BookGenre.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2),
            ("c", server3),
            ("d", server4)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
                books {
                  nodes {
                    title
                    estimatedDelivery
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
    public async Task Require_DoesNotLeak_RequirementOnlyChild_When_ClientSelectsParent()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<BookCatalog.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<BookInventory.Query>());

        using var server3 = CreateSourceSchema(
            "c",
            b => b.AddQueryType<BookShipping.Query>());

        using var server4 = CreateSourceSchema(
            "d",
            b => b.AddQueryType<BookGenre.Query>()
                .AddType<BookGenre.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2),
            ("c", server3),
            ("d", server4)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
                books {
                  nodes {
                    title
                    dimension {
                      width
                    }
                    estimatedDelivery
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
    public async Task Require_Enumerable_In_List()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<BookCatalog.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<BookInventory.Query>());

        using var server3 = CreateSourceSchema(
            "c",
            b => b.AddQueryType<BookShipping.Query>());
        using var server4 = CreateSourceSchema(
            "d",
            b => b.AddQueryType<BookGenre.Query>()
                .AddType<BookGenre.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2),
            ("c", server3),
            ("d", server4)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
                books {
                  nodes {
                    title
                    genres {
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

    [Fact(Skip = "Not yet supported")]
    public async Task Require_On_MutationPayload()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            """
            type User {
                id: ID!
                someField: String!
            }

            type Query {
                userById(id: ID!): User @lookup
            }
            """
        );

        var server2 = CreateSourceSchema(
            "B",
            """
            type User {
                id: ID!
                nestedField(someField: String! @require(field: "someField")): NestedType!
            }

            type NestedType {
                otherField: Int!
            }

            type Mutation {
                createUser: CreateUserPayload
            }

            type CreateUserPayload {
                user: User!
            }

            type Query {
                userById(id: ID!): User @lookup @internal
            }
            """
        );

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            mutation {
                createUser {
                    user {
                        nestedField {
                            otherField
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
    public async Task Require_Should_Fulfill_List_Requirement_When_Path_Traverses_Connection_With_Nested_Require()
    {
        // arrange
        // checkout owns subtotal, which requires items(first: 50).nodes[product.discountedPrice] from
        // cart. discountedPrice is owned by promotions and itself requires price, owned by products.
        using var server1 = CreateSourceSchema(
            "cart",
            b => b.AddQueryType<CartService.Query>());

        using var server2 = CreateSourceSchema(
            "products",
            b => b.AddQueryType<ProductPricing.Query>());

        using var server3 = CreateSourceSchema(
            "promotions",
            b => b.AddQueryType<ProductPromotions.Query>());

        using var server4 = CreateSourceSchema(
            "checkout",
            b => b.AddQueryType<CartCheckout.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("cart", server1),
            ("products", server2),
            ("promotions", server3),
            ("checkout", server4)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              cart {
                subtotal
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
                    {"cart":{"subtotal":15}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_Fulfill_Input_Object_List_Requirement_When_Path_Traverses_Connection_With_Nested_Require()
    {
        // arrange
        // same topology as above, the requirement uses the input object list form
        // items(first: 50).nodes[{ unitPrice: product.discountedPrice }].
        using var server1 = CreateSourceSchema(
            "cart",
            b => b.AddQueryType<CartService.Query>());

        using var server2 = CreateSourceSchema(
            "products",
            b => b.AddQueryType<ProductPricing.Query>());

        using var server3 = CreateSourceSchema(
            "promotions",
            b => b.AddQueryType<ProductPromotions.Query>());

        using var server4 = CreateSourceSchema(
            "checkout",
            b => b.AddQueryType<CartCheckout.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("cart", server1),
            ("products", server2),
            ("promotions", server3),
            ("checkout", server4)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              cart {
                lineTotal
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
                    {"cart":{"lineTotal":15}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_Fulfill_Nested_Requirement_When_Two_Fields_Require_It_Next_To_Required_Parent()
    {
        // arrange
        // unitPrice and lineTotal both require product.discountedPrice; product is owned by
        // catalog and discountedPrice by promotions, while the client also selects product
        // next to them.
        using var server1 = CreateSourceSchema(
            "cart",
            b => b.AddQueryType<CartItemPricing.Query>());

        using var server2 = CreateSourceSchema(
            "promotions",
            b => b.AddQueryType<CartItemPromotions.Query>());

        using var server3 = CreateSourceSchema(
            "catalog",
            b => b.AddQueryType<CartItemCatalog.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("cart", server1),
            ("promotions", server2),
            ("catalog", server3)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              item {
                unitPrice
                lineTotal
                product {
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
                    {"item":{"unitPrice":5,"lineTotal":15,"product":{"id":1}}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_Fetch_Served_Parent_From_Requiring_Schema_When_Other_Schema_Serves_Leaf()
    {
        // arrange
        // posts serves author and requires author.yearsOfExperience, which only authors serves.
        using var server1 = CreateSourceSchema(
            "posts",
            b => b.AddQueryType<PostAuthors.Query>());

        using var server2 = CreateSourceSchema(
            "authors",
            b => b.AddQueryType<AuthorExperience.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("posts", server1),
            ("authors", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              feed {
                id
                byNovice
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
                    {"feed":[{"id":1,"byNovice":true,"author":{"id":1}},{"id":2,"byNovice":false,"author":{"id":5}}]}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_Keep_Requirement_And_Client_List_Field_Separate_When_Requiring_Schema_Serves_List()
    {
        // arrange
        // posts serves comments and requires comments(limit: 3)[body], which only comments serves,
        // while the client selects comments(limit: 1).
        using var server1 = CreateSourceSchema(
            "posts",
            b => b.AddQueryType<PostComments.Query>());

        using var server2 = CreateSourceSchema(
            "comments",
            b => b.AddQueryType<CommentBodies.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("posts", server1),
            ("comments", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              feed {
                commentSummary
                comments(limit: 1) {
                  id
                  body
                }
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
                    {"feed":[{"commentSummary":"Comment 1, Comment 2, Comment 3","comments":[{"id":1,"body":"Comment 1"}]}]}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_ForwardClientVariable_When_VariableNameMatchesRequirement()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "titles",
            b => b.AddQueryType<BookTitles.Query>());

        using var server2 = CreateSourceSchema(
            "labels",
            b => b.AddQueryType<BookLabels.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("titles", server1),
            ("labels", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($__fusion_2_title: String!) {
              bookById(id: 1) {
                titleAndId
                label(prefix: $__fusion_2_title)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["__fusion_2_title"] = "Book" });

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
                    {"bookById":{"titleAndId":"Dune (1)","label":"Book 1"}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_ReadEachOwnerName_When_RequiringSchemaServesInterfaceFieldForOneTypeOnly()
    {
        // arrange
        // c keeps Photo.owner external, so the owner of the photo of i1 comes from b.
        using var gateway = await CreateMediaOwnerGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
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
                    {"items":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_ReadEachOwnerName_When_ClientSelectsOwnerNameNextToRequirement()
    {
        // arrange
        using var gateway = await CreateMediaOwnerGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                media {
                  owner {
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
                    {"items":[{"id":"i1","ownerLabel":"Owner Ola","media":{"owner":{"name":"Ola"}}},{"id":"i2","ownerLabel":"Owner Ada","media":{"owner":{"name":"Ada"}}}]}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_FetchItemsOnce_When_ItemOrderChangesBetweenCalls()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
              }
            }
            """);

        // act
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
                    {"items":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(1, calls.Items);
    }

    [Fact]
    public async Task Require_Should_FetchItemsOnce_When_ClientSelectsOwnerIdAndItemOrderChangesBetweenCalls()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                owner {
                  id
                }
              }
            }
            """);

        // act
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
                    {"items":[{"id":"i1","ownerLabel":"Owner Ola","owner":{"id":"o1"}},{"id":"i2","ownerLabel":"Owner Ada","owner":{"id":"o2"}}]}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(1, calls.Items);
    }

    [Fact]
    public async Task Require_Should_ResolveMutationFieldOnce_When_RequirementPathStartsInRequiringSchema()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: false);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createItem(id: "i1") {
                id
                ownerLabel
              }
            }
            """);

        // act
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
                    {"createItem":{"id":"i1","ownerLabel":"Owner Ola"}}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(1, calls.CreateItem);
    }

    [Fact]
    public async Task Require_Should_ResolveEachMutationFieldOnce_When_TwoMutationFieldsSelectRequiringField()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: false);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              a: createItem(id: "i1") {
                id
                ownerLabel
              }
              b: createItem(id: "i2") {
                id
                ownerLabel
              }
            }
            """);

        // act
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
                    {"a":{"id":"i1","ownerLabel":"Owner Ola"},"b":{"id":"i2","ownerLabel":"Owner Ada"}}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(2, calls.CreateItem);
    }

    [Fact]
    public async Task Require_Should_ResolveMutationFieldOnce_When_RequiringFieldIsInMutationPayload()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: false);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createItemPayload(id: "i1") {
                item {
                  id
                  ownerLabel
                }
              }
            }
            """);

        // act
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
                    {"createItemPayload":{"item":{"id":"i1","ownerLabel":"Owner Ola"}}}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(1, calls.CreateItemPayload);
    }

    [Fact]
    public async Task Require_Should_ResolveMutationFieldOnce_When_RequiringFieldIsBelowQueryFieldOfPayload()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createItemPayload(id: "i1") {
                query {
                  items {
                    id
                    ownerLabel
                  }
                }
              }
            }
            """);

        // act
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
                    {"createItemPayload":{"query":{"items":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]}}}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(1, calls.CreateItemPayload);
        Assert.Equal(1, calls.Items);
    }

    [Fact]
    public async Task Require_Should_ResolveMutationFieldOnce_When_RequirementPathStartsAtInterfaceField()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: false);
        using var gateway = await CreateMediaOwnerGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createItem(id: "i1") {
                id
                ownerLabel
              }
            }
            """);

        // act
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
                    {"createItem":{"id":"i1","ownerLabel":"Owner Ola"}}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(1, calls.CreateItem);
    }

    [Fact]
    public async Task Require_Should_ResolveMutationFieldOnce_When_ClientSelectsRequirementPathNextToRequiringField()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: false);
        using var gateway = await CreateMediaOwnerGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createItem(id: "i1") {
                id
                ownerLabel
                media {
                  owner {
                    name
                  }
                }
              }
            }
            """);

        // act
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
                    {"createItem":{"id":"i1","ownerLabel":"Owner Ola","media":{"owner":{"name":"Ola"}}}}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(1, calls.CreateItem);
    }

    [Fact]
    public async Task Require_Should_ReadOwnerNameOfEachEvent_When_SubscriptionEventSelectsRequiringField()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: false);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            subscription {
              onItem {
                id
                ownerLabel
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await AssertAndMatchSnapshotAsync(
            gateway,
            request,
            result,
            results => Assert.Collection(
                results,
                first => Assert.Equal(
                    """
                    {"onItem":{"id":"i1","ownerLabel":"Owner Ola"}}
                    """,
                    first.Data.GetRawText()),
                second => Assert.Equal(
                    """
                    {"onItem":{"id":"i2","ownerLabel":"Owner Ada"}}
                    """,
                    second.Data.GetRawText())));
        Assert.Equal(1, calls.OnItem);
    }

    [Fact]
    public async Task Require_Should_ReadOwnerName_When_RequiringFieldIsSelectedOnNodeField()
    {
        // arrange
        using var gateway = await CreateNodeOwnerLabelGatewayAsync(
            b => b.AddQueryType<NodeOwnerLabelCatalog.Query>());
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              node(id: "SXRlbTppMQ==") {
                id
                ... on Item {
                  ownerLabel
                }
              }
            }
            """);

        // act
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
                    {"node":{"id":"SXRlbTppMQ==","ownerLabel":"Owner Ola"}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_ReadOwnerName_When_RequiringFieldIsSelectedOnNodeFieldAndItemHasLookup()
    {
        // arrange
        using var gateway = await CreateNodeOwnerLabelGatewayAsync(
            b => b.AddQueryType<NodeOwnerLabelCatalog.QueryWithItemLookup>(d => d.Name("Query")));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              node(id: "SXRlbTppMQ==") {
                id
                ... on Item {
                  ownerLabel
                }
              }
            }
            """);

        // act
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
                    {"node":{"id":"SXRlbTppMQ==","ownerLabel":"Owner Ola"}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_ReadOwnerName_When_RequiringTypeIsReachedThroughLookupOfRequiringSchema()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: false);
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema("a", b => b.AddQueryType<FeaturedItems.Query>())),
                ("b", CreateSourceSchema(
                    "b",
                    b => b.AddQueryType<OwnerNameProvider.Query>(),
                    configureServices: services => services.AddSingleton(calls))),
                ("c", CreateSourceSchema(
                    "c",
                    b => b.AddQueryType<OwnerLabelCatalog.Query>(),
                    configureServices: services => services.AddSingleton(calls)))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              featured {
                id
                ownerLabel
              }
            }
            """);

        // act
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
                    {"featured":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Require_Should_DeliverOwnerLabel_When_RequiringFieldIsDeferred()
    {
        // arrange
        using var gateway = await CreateOwnerLabelGatewayAsync(new ResolverCalls(changeItemOrder: false));
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ... @defer {
                  ownerLabel
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        var payloads = await ReadPayloadsWithoutExtensionsAsync(result);

        // assert
        payloads.MatchInlineSnapshots(
            [
                """
                {"data":{"items":[{"id":"i1"},{"id":"i2"}]},"pending":[{"id":"0","path":["items"]}],"hasNext":true}
                """,
                """
                {"incremental":[{"id":"0","subPath":[0],"data":{"ownerLabel":"Owner Ola"}},{"id":"0","subPath":[1],"data":{"ownerLabel":"Owner Ada"}}],"completed":[{"id":"0"}],"hasNext":false}
                """
            ]);
    }

    [Fact]
    public async Task Require_Should_DeliverOwnerLabel_When_RequiringFieldWithInterfacePathIsDeferred()
    {
        // arrange
        using var gateway = await CreateMediaOwnerGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ... @defer {
                  ownerLabel
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        var payloads = await ReadPayloadsWithoutExtensionsAsync(result);

        // assert
        payloads.MatchInlineSnapshots(
            [
                """
                {"data":{"items":[{"id":"i1"},{"id":"i2"}]},"pending":[{"id":"0","path":["items"]}],"hasNext":true}
                """,
                """
                {"incremental":[{"id":"0","subPath":[0],"data":{"ownerLabel":"Owner Ola"}},{"id":"0","subPath":[1],"data":{"ownerLabel":"Owner Ada"}}],"completed":[{"id":"0"}],"hasNext":false}
                """
            ]);
    }

    [Fact]
    public async Task Require_Should_ReadEachOwnerName_When_OtherFieldIsDeferred()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateMediaOwnerGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel
                ... @defer {
                  media {
                    id
                  }
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        var payloads = await ReadPayloadsWithoutExtensionsAsync(result);

        // assert
        payloads.MatchInlineSnapshots(
            [
                """
                {"data":{"items":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]},"pending":[{"id":"0","path":["items"]}],"hasNext":true}
                """,
                """
                {"incremental":[{"id":"0","subPath":[0],"data":{"media":{"id":"m1"}}},{"id":"0","subPath":[1],"data":{"media":{"id":"m2"}}}],"completed":[{"id":"0"}],"hasNext":false}
                """
            ]);
        Assert.Equal(1, calls.Items);
    }

    [Fact]
    public async Task Require_Should_ReadNoRequirement_When_RequiringFieldIsExcluded()
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ownerLabel @include(if: false)
              }
            }
            """);

        // act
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
                    {"items":[{"id":"i1"},{"id":"i2"}]}
                    """,
                    response.Data.GetRawText());
            });
        Assert.Equal(1, calls.Items);
        Assert.Equal(0, calls.ProviderLookups);
    }

    [Theory]
    [InlineData(
        false,
        false,
        """{"items":[{"id":"i1"},{"id":"i2"}]}""",
        0,
        "NoneIncluded")]
    [InlineData(
        false,
        true,
        """{"items":[{"id":"i1","owner":{"name":"Ola","id":"o1"}},{"id":"i2","owner":{"name":"Ada","id":"o2"}}]}""",
        2,
        "ClientPathIncluded")]
    [InlineData(
        true,
        false,
        """{"items":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]}""",
        2,
        "RequiringFieldIncluded")]
    [InlineData(
        true,
        true,
        """{"items":[{"id":"i1","owner":{"name":"Ola","id":"o1"},"ownerLabel":"Owner Ola"},"""
            + """{"id":"i2","owner":{"name":"Ada","id":"o2"},"ownerLabel":"Owner Ada"}]}""",
        4,
        "BothIncluded")]
    public async Task Require_Should_ReadIncludedSelections_When_RequiringFieldAndClientPathHaveDifferentConditions(
        bool requiringField,
        bool clientPath,
        string expectedData,
        int expectedProviderLookups,
        string postFix)
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateOwnerLabelGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($requiringField: Boolean!, $clientPath: Boolean!) {
              items {
                id
                owner @include(if: $clientPath) {
                  name
                  id
                }
                ownerLabel @include(if: $requiringField)
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["requiringField"] = requiringField,
                ["clientPath"] = clientPath
            });

        // act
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
                Assert.Equal(expectedData, response.Data.GetRawText());
            },
            postFix);
        Assert.Equal(1, calls.Items);
        Assert.Equal(expectedProviderLookups, calls.ProviderLookups);
    }

    [Theory]
    [InlineData(
        false,
        false,
        """{"items":[{"id":"i1"},{"id":"i2"}]}""",
        0,
        "NoneIncluded")]
    [InlineData(
        false,
        true,
        """{"items":[{"id":"i1","media":{"owner":{"name":"Ola"}}},{"id":"i2","media":{"owner":{"name":"Ada"}}}]}""",
        2,
        "ClientPathIncluded")]
    [InlineData(
        true,
        false,
        """{"items":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]}""",
        2,
        "RequiringFieldIncluded")]
    [InlineData(
        true,
        true,
        """{"items":[{"id":"i1","media":{"owner":{"name":"Ola"}},"ownerLabel":"Owner Ola"},"""
            + """{"id":"i2","media":{"owner":{"name":"Ada"}},"ownerLabel":"Owner Ada"}]}""",
        4,
        "BothIncluded")]
    public async Task Require_Should_ReadIncludedSelections_When_InterfacePathOfClientHasOtherCondition(
        bool requiringField,
        bool clientPath,
        string expectedData,
        int expectedProviderLookups,
        string postFix)
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateMediaOwnerGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($requiringField: Boolean!, $clientPath: Boolean!) {
              items {
                id
                media @include(if: $clientPath) {
                  owner {
                    name
                  }
                }
                ownerLabel @include(if: $requiringField)
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["requiringField"] = requiringField,
                ["clientPath"] = clientPath
            });

        // act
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
                Assert.Equal(expectedData, response.Data.GetRawText());
            },
            postFix);
        Assert.Equal(1, calls.Items);
        Assert.Equal(expectedProviderLookups, calls.ProviderLookups);
    }

    [Theory]
    [InlineData(
        false,
        true,
        """{"items":[{"id":"i1","y":"Owner Ola"},{"id":"i2","y":"Owner Ada"}]}""",
        "SecondIncluded")]
    [InlineData(
        true,
        false,
        """{"items":[{"id":"i1","x":"Owner Ola"},{"id":"i2","x":"Owner Ada"}]}""",
        "FirstIncluded")]
    public async Task Require_Should_ReadIncludedAlias_When_AliasesOfRequiringFieldHaveDifferentConditions(
        bool first,
        bool second,
        string expectedData,
        string postFix)
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateConditionalOwnerGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($first: Boolean!, $second: Boolean!) {
              items {
                id
                x: ownerLabel @include(if: $first)
                y: ownerLabel @include(if: $second)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["first"] = first, ["second"] = second });

        // act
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
                Assert.Equal(expectedData, response.Data.GetRawText());
            },
            postFix);
        Assert.Equal(1, calls.Items);
        Assert.Equal(2, calls.ProviderLookups);
    }

    [Theory]
    [InlineData(
        false,
        true,
        """{"items":[{"id":"i1","ownerTag":"Tag Ola"},{"id":"i2","ownerTag":"Tag Ada"}]}""",
        "SecondIncluded")]
    [InlineData(
        true,
        false,
        """{"items":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]}""",
        "FirstIncluded")]
    public async Task Require_Should_ReadIncludedField_When_RequiringFieldsWithSamePathHaveDifferentConditions(
        bool first,
        bool second,
        string expectedData,
        string postFix)
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateConditionalOwnerGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($first: Boolean!, $second: Boolean!) {
              items {
                id
                ownerLabel @include(if: $first)
                ownerTag @include(if: $second)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["first"] = first, ["second"] = second });

        // act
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
                Assert.Equal(expectedData, response.Data.GetRawText());
            },
            postFix);
        Assert.Equal(1, calls.Items);
        Assert.Equal(2, calls.ProviderLookups);
    }

    [Theory]
    [InlineData(
        false,
        true,
        """{"items":[{"id":"i1","cityLabel":"City Oslo"},{"id":"i2","cityLabel":"City Bern"}]}""",
        "SecondIncluded")]
    [InlineData(
        true,
        false,
        """{"items":[{"id":"i1","ownerLabel":"Owner Ola"},{"id":"i2","ownerLabel":"Owner Ada"}]}""",
        "FirstIncluded")]
    public async Task Require_Should_ReadIncludedField_When_RequiringFieldsWithDifferentPathsHaveDifferentConditions(
        bool first,
        bool second,
        string expectedData,
        string postFix)
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateConditionalOwnerGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($first: Boolean!, $second: Boolean!) {
              items {
                id
                ownerLabel @include(if: $first)
                cityLabel @include(if: $second)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["first"] = first, ["second"] = second });

        // act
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
                Assert.Equal(expectedData, response.Data.GetRawText());
            },
            postFix);
        Assert.Equal(1, calls.Items);
        Assert.Equal(2, calls.ProviderLookups);
    }

    [Theory]
    [InlineData(
        false,
        true,
        """{"items":[{"id":"i1","y":"Media Ola"},{"id":"i2","y":"Media Ada"}]}""",
        "SecondIncluded")]
    [InlineData(
        true,
        false,
        """{"items":[{"id":"i1","x":"Media Ola"},{"id":"i2","x":"Media Ada"}]}""",
        "FirstIncluded")]
    public async Task Require_Should_ReadIncludedAlias_When_AliasesWithNestedPathHaveDifferentConditions(
        bool first,
        bool second,
        string expectedData,
        string postFix)
    {
        // arrange
        var calls = new ResolverCalls(changeItemOrder: true);
        using var gateway = await CreateConditionalOwnerGatewayAsync(calls);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($first: Boolean!, $second: Boolean!) {
              items {
                id
                x: mediaLabel @include(if: $first)
                y: mediaLabel @include(if: $second)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["first"] = first, ["second"] = second });

        // act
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
                Assert.Equal(expectedData, response.Data.GetRawText());
            },
            postFix);
        Assert.Equal(1, calls.Items);
        Assert.Equal(2, calls.ProviderLookups);
    }

    private static async Task<List<string>> ReadPayloadsWithoutExtensionsAsync(GraphQLHttpResponse result)
    {
        var body = await result.HttpResponseMessage.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        var payloads = new List<string>();

        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var document = JsonDocument.Parse(line);
            var payload = new Dictionary<string, JsonElement>();

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!property.NameEquals("extensions"))
                {
                    payload.Add(property.Name, property.Value);
                }
            }

            payloads.Add(JsonSerializer.Serialize(payload));
        }

        return payloads;
    }

    private Task<Gateway> CreateOwnerLabelGatewayAsync(ResolverCalls calls)
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema(
                    "b",
                    b => b.AddQueryType<OwnerNameProvider.Query>(),
                    configureServices: services => services.AddSingleton(calls))),
                ("c", CreateOwnerLabelCatalog(calls))
            ],
            enableGlobalObjectIdentification: false);

    private TestServer CreateOwnerLabelCatalog(ResolverCalls calls)
        => CreateSourceSchema(
            "c",
            b => b
                .AddQueryType<OwnerLabelCatalog.Query>()
                .AddMutationType<OwnerLabelCatalog.Mutation>()
                .AddSubscriptionType<OwnerLabelCatalog.Subscription>(),
            configureServices: services => services.AddSingleton(calls));

    private Task<Gateway> CreateConditionalOwnerGatewayAsync(ResolverCalls calls)
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema(
                    "b",
                    b => b.AddQueryType<OwnerAddressProvider.Query>(),
                    configureServices: services => services.AddSingleton(calls))),
                ("c", CreateSourceSchema(
                    "c",
                    b => b.AddQueryType<ConditionalOwnerCatalog.Query>(),
                    configureServices: services => services.AddSingleton(calls)))
            ],
            enableGlobalObjectIdentification: false);

    private Task<Gateway> CreateNodeOwnerLabelGatewayAsync(Action<IRequestExecutorBuilder> configureQuery)
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema(
                    "b",
                    b => b.AddQueryType<OwnerNameProvider.Query>(),
                    configureServices: services => services.AddSingleton(new ResolverCalls(changeItemOrder: false)))),
                ("c", CreateSourceSchema(
                    "c",
                    b =>
                    {
                        configureQuery(b);
                        b.AddGlobalObjectIdentification(o => o.MarkNodeFieldAsLookup = true);
                    }))
            ],
            enableGlobalObjectIdentification: true);

    private async Task<Gateway> CreateMediaOwnerGatewayAsync(ResolverCalls calls)
    {
        var catalog = CreateSourceSchema(
            "c",
            b => b
                .AddQueryType<MediaOwnerCatalog.Query>()
                .AddMutationType<MediaOwnerCatalog.Mutation>()
                .AddType<MediaOwnerCatalog.Photo>()
                .AddType<MediaOwnerCatalog.Video>(),
            configureServices: services => services.AddSingleton(calls));

        var provider = CreateSourceSchema(
            "b",
            b => b.AddQueryType<MediaOwnerProvider.Query>(),
            configureServices: services => services.AddSingleton(calls));

        return await CreateCompositeSchemaAsync(
            [("b", provider), ("c", catalog)],
            enableGlobalObjectIdentification: false);
    }

    private async Task<Gateway> CreateMediaOwnerGatewayAsync()
    {
        var calls = new ResolverCalls(changeItemOrder: false);
        var catalog = CreateSourceSchema(
            "c",
            b => b
                .AddQueryType<MediaOwnerCatalog.Query>()
                .AddType<MediaOwnerCatalog.Photo>()
                .AddType<MediaOwnerCatalog.Video>(),
            configureServices: services => services.AddSingleton(calls));

        var provider = CreateSourceSchema(
            "b",
            b => b.AddQueryType<MediaOwnerProvider.Query>(),
            configureServices: services => services.AddSingleton(calls));

        return await CreateCompositeSchemaAsync(
            [("b", provider), ("c", catalog)],
            enableGlobalObjectIdentification: false);
    }

    private static class NullableLeafFieldRequirement
    {
        public sealed class Query
        {
            [Lookup]
            public Product? GetProductById([ID] int id) => new Product(id);
        }

        public sealed record Product([property: ID] int Id)
        {
            public string GetFieldWithNullableRequirement([Require("nullableField")] string? nullableArgument)
            {
                return nullableArgument is null ? "Required field is null" : "Required field is not null";
            }
        }
    }

    private static class NullableObjectFieldRequirement
    {
        public sealed class Query
        {
            [Lookup]
            public Product? GetProductById([ID] int id) => new Product(id);
        }

        public sealed record Product([property: ID] int Id)
        {
            public string GetFieldWithNullableRequirement([Require("nullableObject.field")] string? nullableArgument)
            {
                return nullableArgument is null ? "Required field is null" : "Required field is not null";
            }
        }
    }

    private static class CartWithPromoCodeRequirement
    {
        public sealed class Query
        {
            [Lookup]
            public Cart? GetCartById([ID] int id) => new Cart(id);
        }

        public sealed record Cart([property: ID] int Id)
        {
            public int GetDiscountPercent(
                [Require("promoCode.{ discountPercent isExpired }")] PromoInput? promo)
                => promo is null || promo.IsExpired ? 0 : promo.DiscountPercent;
        }

        public sealed class PromoInput
        {
            public required int DiscountPercent { get; set; }

            public required bool IsExpired { get; set; }
        }
    }

    private static class Promotions
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Cart? GetCartById([ID] int id) => new Cart(id);
        }

        public sealed record Cart([property: ID] int Id)
        {
            public PromoCode? PromoCode
                => Id == 1 ? new PromoCode("SAVE10", 10, false) : null;
        }

        public sealed record PromoCode(string Code, int DiscountPercent, bool IsExpired);
    }

    public static class BookCatalog
    {
        private static readonly Dictionary<int, Book> s_books = new()
        {
            {
                1, new Book { Id = 1, Title = "The Great Gatsby", Author = new Author { Id = 1 }, GenreIds = [1, 3] }
            },
            { 2, new Book { Id = 2, Title = "1984", Author = new Author { Id = 2 }, GenreIds = [2, 3] } },
            { 3, new Book { Id = 3, Title = "The Catcher in the Rye", Author = new Author { Id = 3 }, GenreIds = [1] } }
        };

        public class Query
        {
            [UsePaging]
            public Book[] GetBooks()
                => s_books.Values.ToArray();

            [Lookup]
            [Shareable]
            public Book? GetBook(int id)
                => s_books.TryGetValue(id, out var book) ? book : null;
        }

        public class Book
        {
            public int Id { get; set; }

            public required string Title { get; set; }

            public required Author Author { get; set; }

            public required IEnumerable<int> GenreIds { get; set; }
        }

        public class Author
        {
            public int Id { get; set; }
        }
    }

    public static class BookInventory
    {
        private static readonly Dictionary<int, Book> s_books = new()
        {
            { 1, new Book { Id = 1, Dimension = new BookDimension { Width = 100, Height = 200 } } },
            { 2, new Book { Id = 2, Dimension = new BookDimension { Width = 150, Height = 300 } } },
            { 3, new Book { Id = 3, Dimension = new BookDimension { Width = 200, Height = 400 } } }
        };

        public class Query
        {
            [Lookup]
            [Shareable]
            public Book? GetBook(int id)
                => s_books.TryGetValue(id, out var book) ? book : null;
        }

        public class Book
        {
            public int Id { get; set; }

            public required BookDimension Dimension { get; set; }
        }

        public class BookDimension
        {
            public int Width { get; set; }

            public int Height { get; set; }
        }
    }

    public static class BookGenre
    {
        private static readonly Dictionary<int, Genre> s_books = new()
        {
            { 1, new Genre { Id = 1, Name = "Fiction" } },
            { 2, new Genre { Id = 2, Name = "Science Fiction" } },
            { 3, new Genre { Id = 3, Name = "Classic" } }
        };

        public class Query
        {
            [Lookup]
            [Shareable]
            public Book? GetBook(int id)
                => new() { Id = id };
        }

        public class Genre
        {
            public required int Id { get; set; }
            public required string Name { get; set; }
        }

        public class Book
        {
            public int Id { get; set; }

            public IEnumerable<Genre> Genres(
                [Require("genreIds")] IEnumerable<int> genreIds)
            {
                return genreIds.Select(id => s_books[id]);
            }
        }
    }

    public static class BookShipping
    {
        public class Query
        {
            [Lookup]
            [Shareable]
            public Book? GetBook(int id)
                => new() { Id = id };
        }

        public class Book
        {
            public required int Id { get; set; }

            public int EstimatedDelivery(
                [Require(
                    """
                    {
                      title,
                      width: dimension.width,
                      height: dimension.height
                    }
                    """)]
                BookDimensionInput dimension)
            {
                return dimension.Width + dimension.Height;
            }
        }
    }

    public class BookDimensionInput
    {
        public required string Title { get; set; }

        public required int Width { get; set; }

        public required int Height { get; set; }
    }

    public static class CartService
    {
        public class Query
        {
            public Cart GetCart() => new() { Id = 1 };

            [Lookup]
            [Internal]
            public Cart? GetCartById(int id) => new() { Id = id };

            [Lookup]
            [Internal]
            public Product? GetProductById(int id) => new() { Id = id };
        }

        public class Cart
        {
            public int Id { get; set; }

            [UsePaging]
            public CartItem[] GetItems() =>
            [
                new CartItem { Product = new Product { Id = 1 } },
                new CartItem { Product = new Product { Id = 2 } }
            ];
        }

        public class CartItem
        {
            public required Product Product { get; set; }
        }

        public class Product
        {
            public int Id { get; set; }
        }
    }

    public static class CartCheckout
    {
        public class Query
        {
            [Lookup]
            [Internal]
            public Cart? GetCartById(int id) => new() { Id = id };
        }

        public class Cart
        {
            public int Id { get; set; }

            public double GetSubtotal(
                [Require("items(first: 50).nodes[product.discountedPrice]")] List<double>? lines)
                => lines?.Sum() ?? -1;

            public double GetLineTotal(
                [Require("items(first: 50).nodes[{ unitPrice: product.discountedPrice }]")] List<CartLineInput>? lines)
                => lines?.Sum(line => line.UnitPrice) ?? -1;
        }

        public class CartLineInput
        {
            public double UnitPrice { get; set; }
        }
    }

    public static class ProductPricing
    {
        public class Query
        {
            [Lookup]
            [Internal]
            public Product? GetProductById(int id) => new() { Id = id };
        }

        public class Product
        {
            public int Id { get; set; }

            public double GetPrice() => Id * 10;
        }
    }

    public static class ProductPromotions
    {
        public class Query
        {
            [Lookup]
            [Internal]
            public Product? GetProductById(int id) => new() { Id = id };
        }

        public class Product
        {
            public int Id { get; set; }

            public double GetDiscountedPrice([Require("price")] double price) => price / 2;
        }
    }

    public static class CartItemPricing
    {
        public class Query
        {
            public CartItem GetItem() => new() { Id = 1, Quantity = 3 };

            [Lookup]
            [Internal]
            public CartItem? GetCartItemById(int id) => new() { Id = id, Quantity = 3 };
        }

        public class CartItem
        {
            public int Id { get; set; }

            public int Quantity { get; set; }

            public double GetUnitPrice([Require("product.discountedPrice")] double price) => price;

            public double GetLineTotal([Require("product.discountedPrice")] double price) => price * Quantity;
        }
    }

    public static class CartItemCatalog
    {
        public class Query
        {
            [Lookup]
            [Internal]
            public CartItem? GetCartItemById(int id) => new() { Id = id, Product = new Product { Id = id } };
        }

        public class CartItem
        {
            public int Id { get; set; }

            public required Product Product { get; set; }
        }

        public class Product
        {
            [Shareable]
            public int Id { get; set; }
        }
    }

    public static class CartItemPromotions
    {
        public class Query
        {
            [Lookup]
            [Internal]
            public Product? GetProductById(int id) => new() { Id = id };
        }

        public class Product
        {
            public int Id { get; set; }

            public double GetDiscountedPrice() => Id * 5;
        }
    }

    public static class PostAuthors
    {
        public class Query
        {
            public Post[] GetFeed() =>
            [
                new Post { Id = 1, Author = new Author { Id = 1 } },
                new Post { Id = 2, Author = new Author { Id = 5 } }
            ];

            [Lookup]
            [Internal]
            public Post? GetPostById(int id)
                => new() { Id = id, Author = new Author { Id = id == 1 ? 1 : 5 } };
        }

        public class Post
        {
            public int Id { get; set; }

            public required Author Author { get; set; }

            public bool GetByNovice([Require("author.yearsOfExperience")] int yearsOfExperience)
                => yearsOfExperience < 3;
        }

        public class Author
        {
            [Shareable]
            public int Id { get; set; }
        }
    }

    public static class AuthorExperience
    {
        public class Query
        {
            [Lookup]
            [Internal]
            public Author? GetAuthorById(int id) => new() { Id = id };
        }

        public class Author
        {
            public int Id { get; set; }

            public int GetYearsOfExperience() => Id;
        }
    }

    public static class PostComments
    {
        public class Query
        {
            public Post[] GetFeed() => [new Post { Id = 1 }];

            [Lookup]
            [Internal]
            public Post? GetPostById(int id) => new() { Id = id };
        }

        public class Post
        {
            public int Id { get; set; }

            public Comment[] GetComments(int limit)
                => [.. Enumerable.Range(1, limit).Select(id => new Comment { Id = id })];

            public string GetCommentSummary([Require("comments(limit: 3)[body]")] string[] bodies)
                => string.Join(", ", bodies);
        }

        public class Comment
        {
            [Shareable]
            public int Id { get; set; }
        }
    }

    public static class CommentBodies
    {
        public class Query
        {
            [Lookup]
            [Internal]
            public Comment? GetCommentById(int id) => new() { Id = id };
        }

        public class Comment
        {
            public int Id { get; set; }

            public string GetBody() => $"Comment {Id}";
        }
    }

    public static class BookTitles
    {
        public class Query
        {
            [Lookup]
            public Book? GetBookById(int id) => new(id, "Dune");
        }

        public record Book(int Id, string Title);
    }

    public static class BookLabels
    {
        public class Query
        {
            [Lookup]
            [Internal]
            public Book? GetBookById(int id) => new(id);
        }

        public record Book(int Id)
        {
            public string GetTitleAndId([Require("title")] string title) => $"{title} ({Id})";

            public string GetLabel(string prefix) => $"{prefix} {Id}";
        }
    }

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // c lists the item i1 with the photo m1 and the item i2 with the video m2, and requires the
    // owner name of the media itself. Photo.owner is external in c, and c serves no Owner.name.
    public static class MediaOwnerCatalog
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] ResolverCalls calls)
                => calls.GetItems<Item>(new("i1"), new("i2"));

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public IMedia? GetMedia() => Id == "i1" ? new Photo("m1") : new Video("m2");

            public string GetOwnerLabel([Require("media.owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            string Id { get; }

            Owner? Owner { get; }
        }

        [EntityKey("id")]
        public sealed record Photo(string Id) : IMedia
        {
            [ExternalField]
            public Owner? Owner => null;
        }

        public sealed record Video(string Id) : IMedia
        {
            public Owner? Owner => new("o2");
        }

        public sealed class Mutation
        {
            public Item CreateItem(string id, [Service] ResolverCalls calls)
            {
                calls.CountCreateItem();
                return new Item(id);
            }
        }

        [EntityKey("id")]
        public sealed record Owner(string Id);
    }

    // Counts the calls of the resolvers of c and of the lookups of b. With changeItemOrder, every
    // second call of items returns the items in reverse order.
    public sealed class ResolverCalls(bool changeItemOrder)
    {
        private int _items;
        private int _createItem;
        private int _createItemPayload;
        private int _onItem;
        private int _providerLookups;

        public int Items => _items;

        public int CreateItem => _createItem;

        public int CreateItemPayload => _createItemPayload;

        public int OnItem => _onItem;

        public int ProviderLookups => _providerLookups;

        public List<TItem> GetItems<TItem>(TItem first, TItem second)
            => Interlocked.Increment(ref _items) % 2 == 0 && changeItemOrder
                ? [second, first]
                : [first, second];

        public void CountCreateItem() => Interlocked.Increment(ref _createItem);

        public void CountCreateItemPayload() => Interlocked.Increment(ref _createItemPayload);

        public void CountOnItem() => Interlocked.Increment(ref _onItem);

        public void CountProviderLookup() => Interlocked.Increment(ref _providerLookups);
    }

    // c serves the owner o1 of i1 and o2 of i2 and requires the owner name, which only b serves.
    public static class OwnerLabelCatalog
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] ResolverCalls calls)
                => calls.GetItems<Item>(new("i1"), new("i2"));

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed class Mutation
        {
            public Item CreateItem(string id, [Service] ResolverCalls calls)
            {
                calls.CountCreateItem();
                return new Item(id);
            }

            public Payload CreateItemPayload(string id, [Service] ResolverCalls calls)
            {
                calls.CountCreateItemPayload();
                return new Payload(new Item(id));
            }
        }

        public sealed record Payload(Item Item)
        {
            public Query GetQuery() => new();
        }

        public sealed class Subscription
        {
            public async IAsyncEnumerable<Item> OnItemStream([Service] ResolverCalls calls)
            {
                calls.CountOnItem();
                await Task.Yield();
                yield return new Item("i1");
                yield return new Item("i2");
            }

            [Subscribe(With = nameof(OnItemStream))]
            public Item OnItem([EventMessage] Item item) => item;
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public Owner? GetOwner() => new(Id == "i1" ? "o1" : "o2");

            public string GetOwnerLabel([Require("owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
        }

        [EntityKey("id")]
        public sealed record Owner(string Id);
    }

    // c serves the owner o1 of i1 and o2 of i2, directly and through the media of the item, and
    // the cities Oslo of ad1 and Bern of ad2; b serves the owner names and addresses.
    public static class ConditionalOwnerCatalog
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] ResolverCalls calls)
                => calls.GetItems<Item>(new("i1"), new("i2"));

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);

            [Lookup]
            [Internal]
            public Address? GetAddressById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public Owner? GetOwner() => new(Id == "i1" ? "o1" : "o2");

            public Media? GetMedia() => new(Id == "i1" ? "m1" : "m2");

            public string GetOwnerLabel([Require("owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";

            public string GetOwnerTag([Require("owner.name")] string? name)
                => name is null ? "no owner name received" : $"Tag {name}";

            public string GetCityLabel([Require("owner.address.city")] string? city)
                => city is null ? "no city received" : $"City {city}";

            public string GetMediaLabel([Require("media.owner.name")] string? name)
                => name is null ? "no owner name received" : $"Media {name}";
        }

        public sealed record Media(string Id)
        {
            public Owner? GetOwner() => new(Id == "m1" ? "o1" : "o2");
        }

        [EntityKey("id")]
        public sealed record Owner(string Id);

        [EntityKey("id")]
        public sealed record Address(string Id)
        {
            public string City => Id == "ad1" ? "Oslo" : "Bern";
        }
    }

    // b serves the names Ola of o1 and Ada of o2, and their addresses ad1 and ad2.
    public static class OwnerAddressProvider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Owner? GetOwnerById(string id, [Service] ResolverCalls calls)
            {
                calls.CountProviderLookup();
                return new Owner(id);
            }
        }

        [EntityKey("id")]
        public sealed record Owner(string Id)
        {
            public string? Name => Id == "o1" ? "Ola" : "Ada";

            public Address? GetAddress() => new(Id == "o1" ? "ad1" : "ad2");
        }

        [EntityKey("id")]
        public sealed record Address(string Id);
    }

    // c serves the item i1 through node(id:), with or without an internal lookup of Item.
    public static class NodeOwnerLabelCatalog
    {
        public sealed class Query
        {
            public List<Item> GetItems() => [new("i1"), new("i2")];
        }

        public sealed class QueryWithItemLookup
        {
            [Lookup]
            [Internal]
            public Item? GetItemById([ID] string id) => new(id);
        }

        [Node]
        [EntityKey("id")]
        public sealed record Item([property: ID] string Id)
        {
            [NodeResolver]
            public static Item Get(string id) => new(id);

            public OwnerLabelCatalog.Owner? GetOwner() => new(Id == "i1" ? "o1" : "o2");

            public string GetOwnerLabel([Require("owner.name")] string? name)
                => name is null ? "no owner name received" : $"Owner {name}";
        }
    }

    // a lists the featured items i1 and i2, which c only knows through its Item lookup.
    public static class FeaturedItems
    {
        public sealed class Query
        {
            public List<Item> GetFeatured() => [new("i1"), new("i2")];
        }

        [EntityKey("id")]
        public sealed record Item(string Id);
    }

    // b serves the names of the owners o1 (Ola) and o2 (Ada) through an internal lookup.
    public static class OwnerNameProvider
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Owner? GetOwnerById(string id, [Service] ResolverCalls calls)
            {
                calls.CountProviderLookup();
                return new Owner(id, id == "o1" ? "Ola" : "Ada");
            }
        }

        [EntityKey("id")]
        public sealed record Owner(string Id, string? Name);
    }

    // b serves the owner Ola of the photo m1 and the names of all owners.
    public static class MediaOwnerProvider
    {
        public sealed class Query
        {
            [Lookup]
            public Photo? GetPhotoById(string id, [Service] ResolverCalls calls)
            {
                calls.CountProviderLookup();
                return new Photo(id);
            }

            [Lookup]
            public Owner? GetOwnerById(string id, [Service] ResolverCalls calls)
            {
                calls.CountProviderLookup();
                return new Owner(id, id == "o1" ? "Ola" : "Ada");
            }
        }

        [EntityKey("id")]
        public sealed record Photo(string Id)
        {
            public Owner? Owner => new("o1", "Ola");
        }

        [EntityKey("id")]
        public sealed record Owner(string Id, string? Name);
    }
}
