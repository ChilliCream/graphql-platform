using System.Text.Json;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;

namespace HotChocolate.Fusion;

public sealed class GlobalObjectIdentificationTests : FusionTestBase
{
    [Fact]
    public async Task Node_Entry_With_Required_Field_And_Nested_Lookup()
    {
        // arrange
        using var products = CreateSourceSchema(
            "PRODUCTS",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Product implements Node @key(fields: "productId") {
              productId: Int!
              id: ID!
              reviewAudience: String!
            }
            """);
        using var reviews = CreateSourceSchema(
            "REVIEWS",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Product @key(fields: "productId") {
              productId: Int!
              reviews(
                audience: String! @require(field: "reviewAudience"))
                : [Review!]
            }

            type Review implements Node {
              id: ID!
              author: User
            }

            type User @key(fields: "userId") {
              userId: ID!
            }
            """);
        using var users = CreateSourceSchema(
            "USERS",
            """
            type Query {
              userById(id: ID! @is(field: "userId")): User @lookup @internal
            }

            type User @key(fields: "userId") {
              userId: ID!
              name: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("PRODUCTS", products),
            ("REVIEWS", reviews),
            ("USERS", users)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query GetProduct($id: ID!) {
              node(id: $id) {
                ... on Product {
                  reviews {
                    author {
                      name
                    }
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["id"] = /* Product:1 */ "UHJvZHVjdDox"
            });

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
                    {"node":{"reviews":[{"author":{"name":"User: VXNlcjozNTcxODUzNTkw"}},{"author":{"name":"User: VXNlcjoxMzczMDIyNzIz"}},{"author":{"name":"User: VXNlcjozNzk3NTEwMTM0"}}]}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Node_Should_ResolveRequiringField_When_OnlyRequiringSchemaOwnsKey()
    {
        // arrange
        using var a = CreateSourceSchema(
            "a",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Chat implements Node @key(fields: "id") {
              id: ID!
              title: String
              summary(text: String @require(field: "text")): String
            }
            """);
        using var b = CreateSourceSchema(
            "b",
            """
            type Query {
              chatById(id: ID!): Chat @lookup @internal
            }

            type Chat @key(fields: "id") {
              id: ID! @external
              text: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", a),
            ("b", b)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query GetChat($id: ID!) {
              node(id: $id) {
                ... on Chat {
                  summary
                }
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["id"] = /* Chat:1 */ "Q2hhdDox"
            });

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
                    {"node":{"summary":"Chat: Q2hhdDox"}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Node_Entry_Should_Resolve_When_Required_Field_Is_In_Conditional_Fragment()
    {
        // arrange
        using var gateway = await CreateNodeEntryWithRequiredFieldGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query GetProduct($id: ID!, $include: Boolean!) {
              node(id: $id) {
                ... on Product @include(if: $include) {
                  reviews {
                    author {
                      name
                    }
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["id"] = /* Product:1 */ "UHJvZHVjdDox",
                ["include"] = true
            });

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
                    {"node":{"reviews":[{"author":{"name":"User: VXNlcjozNTcxODUzNTkw"}},{"author":{"name":"User: VXNlcjoxMzczMDIyNzIz"}},{"author":{"name":"User: VXNlcjozNzk3NTEwMTM0"}}]}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Node_Selections_Should_Resolve_Independently_When_Concrete_Types_Require_Distinct_Lookups()
    {
        // arrange
        using var schemaA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID! @is(field: "id")): Account @lookup @internal
            }

            interface Node {
              id: ID!
              displayName(requirement: String): String!
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              accountRequirement: String! @external
              displayName(
                requirement: String @require(field: "accountRequirement"))
                : String!
            }

            type Chat implements Node @key(fields: "chatId") {
              id: ID! @shareable
              chatId: ID!
              chatRequirement: String!
              displayName(requirement: String): String! @external
            }
            """);
        using var schemaB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              chatById(chatId: ID! @is(field: "chatId")): Chat @lookup @internal
            }

            interface Node {
              id: ID!
              displayName(requirement: String): String!
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              accountRequirement: String!
              displayName(requirement: String): String! @external
            }

            type Chat implements Node @key(fields: "chatId") {
              id: ID! @shareable
              chatId: ID!
              chatRequirement: String! @external
              displayName(
                requirement: String @require(field: "chatRequirement"))
                : String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", schemaA),
            ("B", schemaB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              account: node(id: "QWNjb3VudDox") {
                displayName
              }
              chat: node(id: "Q2hhdDox") {
                displayName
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
                    {"account":{"displayName":"Account: QWNjb3VudDox"},"chat":{"displayName":"Chat: Q2hhdDox"}}
                    """,
                    response.Data.GetRawText());
            });
    }

    [Fact]
    public async Task Concrete_Type_Branch_Requested()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);
        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int!
            }

            type Product implements Node {
              id: ID!
              name: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... on Discussion {
                  title
                  commentCount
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
    public async Task Node_Should_ResolveLookupField_When_UnionFragmentHasNonNodeMember()
    {
        // arrange
        using var contributors = CreateSourceSchema(
            "CONTRIBUTORS",
            """
            type Query {
              node(id: ID!): Node @lookup
              contributors: [CommunityContributor!]!
            }

            interface Node {
              id: ID!
            }

            union CommunityContributor = User | FormerUser

            type User implements Node {
              id: ID!
              name: String
            }

            type FormerUser {
              name: String
            }
            """);
        using var accounts = CreateSourceSchema(
            "ACCOUNTS",
            """
            type Query {
              userById(id: ID! @is(field: "id")): User @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              email: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("CONTRIBUTORS", contributors),
            ("ACCOUNTS", accounts)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # User:1
              node(id: "VXNlcjox") {
                id
                ... on CommunityContributor {
                  ... on User {
                    name
                    email
                  }
                  ... on FormerUser {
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Node_Should_ResolveConditionalLookupField_When_UnionFragmentHasInclude(bool include)
    {
        // arrange
        using var contributors = CreateSourceSchema(
            "CONTRIBUTORS",
            """
            type Query {
              node(id: ID!): Node @lookup
              contributors: [CommunityContributor!]!
            }

            interface Node {
              id: ID!
            }

            union CommunityContributor = User | FormerUser | Bot

            type User implements Node @key(fields: "id") {
              id: ID!
              name: String
            }

            type Bot implements Node @key(fields: "id") {
              id: ID!
              name: String
            }

            type FormerUser {
              name: String
            }
            """);
        using var accounts = CreateSourceSchema(
            "ACCOUNTS",
            """
            type Query {
              userById(id: ID! @is(field: "id")): User @lookup @internal
              botById(id: ID! @is(field: "id")): Bot @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              email: String
            }

            type Bot @key(fields: "id") {
              id: ID!
              owner: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("CONTRIBUTORS", contributors),
            ("ACCOUNTS", accounts)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              # Bot:1
              node(id: "Qm90OjE=") {
                id
                ... on CommunityContributor @include(if: $include) {
                  ... on User {
                    email
                  }
                  ... on Bot {
                    owner
                  }
                  ... on FormerUser {
                    name
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["include"] = include
            });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: include.ToString());
    }

    [Fact]
    public async Task Concrete_Type_Branch_Requested_Abstract_Lookup()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);
        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int!
            }

            type Product implements Node {
              id: ID!
              name: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Product:1
              node(id: "UHJvZHVjdDox") {
                id
                ... on Product {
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
    public async Task Invalid_Id_Requested()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);
        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int!
            }

            type Product implements Node {
              id: ID!
              name: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              node(id: "invalid") {
                ... on Discussion {
                  title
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
    public async Task Node_Should_ReportFirst128IdCharacters_When_InvalidIdIsLonger()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($id: ID!) {
              node(id: $id) {
                __typename
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = new string('!', 200) });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        var error = Assert.Single(response.Errors.EnumerateArray());
        Assert.Equal(
            new string('!', 128) + "...",
            error.GetProperty("extensions").GetProperty("originalValue").GetString());
    }

    [Fact]
    public async Task Id_Of_Unknown_Type_Requested()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);
        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int!
            }

            type Product implements Node {
              id: ID!
              name: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # User:1
              node(id: "VXNlcjox") {
                ... on Discussion {
                  title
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
    public async Task Id_Of_Type_Different_From_Concrete_Type_Selections_Requested()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);
        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int!
            }

            type Product implements Node {
              id: ID!
              name: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Product:1
              node(id: "UHJvZHVjdDox") {
                id
                ... on Discussion {
                  title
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
    public async Task Only_Typename_Selected()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);

        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              authorById(id: ID!): Author @lookup
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Author implements Node {
              id: ID!
              username: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery($id: ID!) {
              node(id: $id) {
                __typename
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Only_Id_And_Typename_Selected()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                id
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
    public async Task Only_TypeName_Selected_On_Concrete_Type()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);
        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... on Discussion {
                  __typename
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

    [Fact(Skip = "This behavior is incorrect")]
    public async Task No_By_Id_Lookup_On_Best_Matching_Source_Schema()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              discussionByName(title: String! @is(field: "title")): Discussion @lookup
            }

            type Discussion @key(fields: "id") {
              id: ID!
              title: String!
              commentCount: Int!
            }
            """);
        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node @key(fields: "title") {
              id: ID!
              title: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... on Discussion {
                  commentCount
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
    public async Task Two_Node_Fields_With_Alias()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);
        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussion(id: ID!): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Discussion:1
              a: node(id: "RGlzY3Vzc2lvbjox") {
                ... on Discussion {
                  title
                }
              }
              # Discussion:2
              b: node(id: "RGlzY3Vzc2lvbjoy") {
                ... on Discussion {
                  title
                  commentCount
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
    public async Task Node_Fields_Should_Resolve_Independently_When_Aliases_Require_Downstream_Lookup()
    {
        // arrange
        using var gateway = await CreateAliasedNodeFieldsGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Discussion:1
              a: node(id: "RGlzY3Vzc2lvbjox") {
                ... on Discussion {
                  title
                  commentCount
                }
              }
              # Discussion:2
              b: node(id: "RGlzY3Vzc2lvbjoy") {
                ... on Discussion {
                  title
                  commentCount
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
    public async Task Node_Field_Alongside_Regular_Root_Selections()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup
              viewer: Viewer
            }

            type Viewer {
              username: String
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery($id: ID!) {
              viewer {
                username
              }
              node(id: $id) {
                __typename
                ... on Discussion {
                  title
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Concrete_Type_Has_Dependency()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              name: String
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node @key(fields: "id") {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int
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
            query testQuery($id: ID!) {
              node(id: $id) {
                ... on Discussion {
                  name
                  commentCount
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Concrete_Type_Selection_Has_Dependency()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              viewerRating: Float!
              product: Product
            }

            type Product @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Product implements Node {
              id: ID!
              name: String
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
            query testQuery($id: ID!) {
              node(id: $id) {
                ... on Discussion {
                  id
                  viewerRating
                  product {
                    name
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Two_Concrete_Types_Selections_Have_Same_Dependency()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              product: Product
            }

            type Product @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Review implements Node {
              id: ID!
              product: Product
            }

            type Product @key(fields: "id") {
              id: ID!
            }
            """);

        using var server3 = CreateSourceSchema(
            "C",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Product implements Node {
              id: ID!
              name: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2),
            ("C", server3)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery($id: ID!) {
              node(id: $id) {
                ... on Discussion {
                  product {
                    name
                  }
                }
                ... on Review {
                  product {
                    name
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Two_Concrete_Types_Selections_Have_Different_Dependencies()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              product: Product
            }

            type Product @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Review implements Node {
              id: ID!
              product: Product
            }

            type Product @key(fields: "id") {
              id: ID!
            }
            """);

        using var server3 = CreateSourceSchema(
            "C",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Product implements Node {
              id: ID!
              name: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2),
            ("C", server3)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery($id: ID!) {
              node(id: $id) {
                ... on Discussion {
                  product {
                    id
                    name
                  }
                }
                ... on Review {
                  product {
                    name
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Selections_On_Interface()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup
            }

            interface Node {
              id: ID!
            }

            interface Votable {
              viewerCanVote: Boolean!
            }

            type Discussion implements Node & Votable {
              id: ID!
              viewerCanVote: Boolean!
              viewerRating: Float!
            }

            type Comment implements Node & Votable {
              id: ID!
              viewerCanVote: Boolean!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery($id: ID!) {
              node(id: $id) {
                ... on Votable {
                  viewerCanVote
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Selections_On_Interface_And_Concrete_Type()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup
            }

            interface Node {
              id: ID!
            }

            interface Votable {
              viewerCanVote: Boolean!
            }

            type Discussion implements Node & Votable {
              id: ID!
              viewerCanVote: Boolean!
              viewerRating: Float!
            }

            type Comment implements Node & Votable {
              id: ID!
              viewerCanVote: Boolean!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery($id: ID!) {
              node(id: $id) {
                ... on Votable {
                  viewerCanVote
                }
                ... on Discussion {
                  viewerRating
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Selections_On_Interface_And_Concrete_Type_Both_Have_Different_Dependencies()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface ProductList {
              products: [Product]
            }

            type Item1 implements Node & ProductList {
              id: ID!
              products: [Product]
            }

            type Item2 implements Node & ProductList {
              id: ID!
              products: [Product]
              singularProduct: Product
            }

            type Product implements Node {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Product implements Node {
              id: ID!
              name: String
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
            query testQuery($id: ID!) {
              node(id: $id) {
                __typename
                id
                ... on ProductList {
                  products {
                    id
                    name
                  }
                }
                ... on Item2 {
                  singularProduct {
                    name
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Item2:1 */ "SXRlbTI6MQ==" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Selections_On_Interface_Selection_Has_Dependency()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface ProductList {
              products: [Product]
            }

            type Item1 implements Node & ProductList {
              id: ID!
              products: [Product]
            }

            type Item2 implements Node & ProductList {
              id: ID!
              products: [Product]
            }

            type Product implements Node {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Product implements Node {
              id: ID!
              name: String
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
            query testQuery($id: ID!) {
              node(id: $id) {
                __typename
                id
                ... on ProductList {
                  products {
                    name
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Item1:1 */ "SXRlbTE6MQ==" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Selections_On_Interface_And_Concrete_Type_Both_Have_Same_Dependency()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup
            }

            interface Node {
              id: ID!
            }

            interface Authorable {
              author: Author
            }

            type Discussion implements Node & Authorable {
              id: ID!
              author: Author
              title: String
            }

            type Author implements Node {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              authorById(id: ID!): Author @lookup
            }

            type Author {
              id: ID!
              username: String
              rating: Int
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
            query testQuery($id: ID!) {
              node(id: $id) {
                __typename
                id
                ... on Authorable {
                  author {
                    username
                  }
                }
                ... on Discussion {
                  author {
                    rating
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["id"] = /* Discussion:1 */ "RGlzY3Vzc2lvbjox" });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Node_Field_Interface_Selection_All_Implementations_In_Same_Subgraph_Only_Node_Lookup()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup
            }

            interface Node {
              id: ID!
            }

            interface IOrder {
              id: ID!
              name: String!
            }

            type Order1 implements Node & IOrder {
              id: ID!
              name: String!
            }

            type Order2 implements Node & IOrder {
              id: ID!
              name: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Order1:1
              node(id: "T3JkZXIxOjE=") {
                ... on IOrder {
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
    public async Task Node_Field_Interface_Selection_With_Nested_Field_From_Other_Subgraph()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              order1ById(id: ID!): Order1 @lookup
              order2ById(id: ID!): Order2 @lookup
              orders: [IOrder!]!
            }

            interface Node {
              id: ID!
            }

            interface IOrder {
              id: ID!
              name: String!
              product: Product!
            }

            type Order1 implements Node & IOrder {
              id: ID!
              name: String!
              product: Product!
            }

            type Order2 implements Node & IOrder {
              id: ID!
              name: String!
              product: Product!
            }

            type Product {
              id: ID! @shareable
            }
            """);

        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              products: [Product!]!
              productById(id: ID!): Product @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Product implements Node {
              id: ID! @shareable
              name: String!
              comments: [Comment!]!
            }

            type Comment {
              content: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              # Order1:1
              node(id: "T3JkZXIxOjE=") {
                ... on IOrder {
                  name
                  product {
                    name
                    comments {
                      content
                    }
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
    public async Task Node_Should_MergeSharedObjectFieldWithRequire_When_SubFieldLivesInAnotherSchema()
    {
        // arrange
        using var accounts = CreateSourceSchema(
            "ACCOUNTS",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID!): Account @lookup
            }

            interface Node {
              id: ID!
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              tier: String!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canRename: Boolean!
            }
            """);
        using var billing = CreateSourceSchema(
            "BILLING",
            """
            type Query {
              accountById(id: ID!): Account @lookup @internal
            }

            type Account @key(fields: "id") {
              id: ID!
              settings(tier: String! @require(field: "tier")): AccountSettings! @shareable
            }

            type AccountSettings {
              canManageBilling: Boolean!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("ACCOUNTS", accounts),
            ("BILLING", billing)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query GetAccount($id: ID!) {
              node(id: $id) {
                ... on Account {
                  settings {
                    canRename
                    canManageBilling
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["id"] = /* Account:1 */ "QWNjb3VudDox"
            });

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
                    {"node":{"settings":{"canRename":true,"canManageBilling":true}}}
                    """,
                    response.Data.GetRawText());
            });
    }

    private Task<Gateway> CreateNodeEntryWithRequiredFieldGatewayAsync()
    {
        var products = CreateSourceSchema(
            "PRODUCTS",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Product implements Node @key(fields: "productId") {
              productId: Int!
              id: ID!
              reviewAudience: String!
            }
            """);
        var reviews = CreateSourceSchema(
            "REVIEWS",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            interface Node {
              id: ID!
            }

            type Product @key(fields: "productId") {
              productId: Int!
              reviews(
                audience: String! @require(field: "reviewAudience"))
                : [Review!]
            }

            type Review implements Node {
              id: ID!
              author: User
            }

            type User @key(fields: "userId") {
              userId: ID!
            }
            """);
        var users = CreateSourceSchema(
            "USERS",
            """
            type Query {
              userById(id: ID! @is(field: "userId")): User @lookup @internal
            }

            type User @key(fields: "userId") {
              userId: ID!
              name: String
            }
            """);

        return CreateCompositeSchemaAsync(
        [
            ("PRODUCTS", products),
            ("REVIEWS", reviews),
            ("USERS", users)
        ]);
    }

    private Task<Gateway> CreateAliasedNodeFieldsGatewayAsync()
    {
        var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(discussionId: ID! @is(field: "id")): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              title: String!
            }
            """);
        var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussion(id: ID!): Discussion @lookup
            }

            interface Node {
              id: ID!
            }

            type Discussion implements Node {
              id: ID!
              commentCount: Int!
            }
            """);

        return CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);
    }
}
