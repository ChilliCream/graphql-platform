using HotChocolate.Language;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public class LookupTests : FusionTestBase
{
    [Fact]
    public async Task Fetch_From_Nested_Internal_Lookup()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<NestedLookups.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<NestedLookups.SourceSchema2.Query>());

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
              books {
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
    public async Task Fetch_OneOf_Lookup_With_Name()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<OneOfLookups.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<OneOfLookups.SourceSchema2.Query>());

        using var server3 = CreateSourceSchema(
            "c",
            b => b.AddQueryType<OneOfLookups.SourceSchema3.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2),
            ("c", server3)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              topAuthor {
                id
                name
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
    public async Task Fetch_OneOf_Lookup_With_Id()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<OneOfLookups.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<OneOfLookups.SourceSchema2.Query>());

        using var server3 = CreateSourceSchema(
            "c",
            b => b.AddQueryType<OneOfLookups.SourceSchema3.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2),
            ("c", server3)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              books {
                author {
                  id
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
    public async Task Lookup_Should_Return_Null_When_Nested_Entity_Not_Found()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<NullLookup.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<NullLookup.SourceSchema2.Query>());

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
              resources {
                displayImage {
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
    public async Task Lookup_Should_Null_Field_When_Nullable_Entity_Not_Found()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<NullableNullLookup.SourceSchema1.Query>());

        using var server2 = CreateSourceSchema(
            "b",
            b => b.AddQueryType<NullableNullLookup.SourceSchema2.Query>());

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
              resources {
                displayImage {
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

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_ReportNonNullErrors_When_InterfaceLookupReturnsNull(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              review: Review!
            }

            type Review {
              id: ID!
              article: Article
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable @null
            }

            interface Node {
              id: ID!
            }

            type Article implements Node @key(fields: "id") {
              id: ID! @shareable
              title: String!
            }
            """);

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
              review {
                article {
                  id
                  title
                }
              }
            }
            """,
            onError: onError);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: "OnError_" + onError);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_ReportNonNullErrors_When_UnionLookupReturnsNull(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              review: Review!
            }

            type Review {
              id: ID!
              article: Article
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              contentById(id: ID!): Content @lookup @null
            }

            union Content = Article

            type Article @key(fields: "id") {
              id: ID! @shareable
              title: String!
            }
            """);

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
              review {
                article {
                  id
                  title
                }
              }
            }
            """,
            onError: onError);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: "OnError_" + onError);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_ReportNonNullErrors_When_InterfaceTypedFieldLookupReturnsNull(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              review: Review!
            }

            type Review {
              id: ID!
              content: Content
            }

            interface Content {
              id: ID!
            }

            type Article implements Content @key(fields: "id") {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable @null
            }

            interface Node {
              id: ID!
            }

            interface Content {
              id: ID!
            }

            type Article implements Node & Content @key(fields: "id") {
              id: ID! @shareable
              title: String!
            }
            """);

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
              review {
                content {
                  id
                  ... on Article {
                    title
                  }
                }
              }
            }
            """,
            onError: onError);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: "OnError_" + onError);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_IgnoreExcludedNonNullFields_When_InterfaceLookupReturnsNull(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              article: Article
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable @null
            }

            interface Node {
              id: ID!
            }

            type Article implements Node @key(fields: "id") {
              id: ID! @shareable
              description: String
              title: String!
              subtitle: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query ($skip: Boolean!, $include: Boolean!) {
              article {
                id
                description
                title @skip(if: $skip)
                subtitle @include(if: $include)
              }
            }
            """,
            onError: onError,
            variables: new Dictionary<string, object?> { ["skip"] = true, ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: "OnError_" + onError);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_ReportNonNullErrors_When_UnionTypedFieldLookupReturnsNull(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              content: Content
            }

            union Content = Article

            type Article @key(fields: "id") {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable @null
              otherContent: Content
            }

            interface Node {
              id: ID!
            }

            union Content = Article

            type Article implements Node @key(fields: "id") {
              id: ID! @shareable
              title: String!
              subtitle: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              content {
                ... on Article {
                  id
                  title
                  subtitle
                }
              }
            }
            """,
            onError: onError);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: "OnError_" + onError);
    }

    [Fact]
    public async Task Lookup_Should_ResolveSharedFieldThroughNodeLookup_When_TypeHasNoOwnLookup()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              viewer: Viewer @shareable
              node(id: ID!): Node @lookup @shareable
            }

            type Viewer @shareable {
              a: String
              user: User @shareable
            }

            interface Node {
              id: ID!
            }

            type User implements Node @key(fields: "id") {
              id: ID! @shareable
              name: String
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              viewer: Viewer @shareable
              node(id: ID!): Node @lookup @shareable
            }

            type Viewer @shareable {
              b: String
              user: User @shareable @null
            }

            interface Node {
              id: ID!
            }

            type User implements Node @key(fields: "id") {
              id: ID! @shareable
              email: String
            }
            """);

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
              viewer {
                a
                b
                user {
                  name
                  email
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
    public async Task Lookup_Should_ResolveField_When_LookupReturnsInaccessibleUnion()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              article: Article
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
              title: String
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              hiddenById(id: ID!): Hidden @lookup @inaccessible
            }

            union Hidden @inaccessible = Article

            type Article @key(fields: "id") {
              id: ID! @shareable
              description: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              article {
                title
                description
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_KeepSharedFields_When_NoAbstractLookupCoversTheObject(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              article: Article @shareable
            }

            interface Content {
              id: ID!
            }

            type Article implements Content @key(fields: "id") {
              id: ID! @shareable
              title: String
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              article: Article @shareable @null
              contentById(id: ID!): Content @lookup
            }

            interface Content {
              id: ID!
            }

            type Video implements Content @key(fields: "id") {
              id: ID!
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
              description: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              article {
                title
                description
              }
            }
            """,
            onError: onError);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: "OnError_" + onError);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_KeepSharedFields_When_UnusedSourceProvidesInterfaceLookup(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              article: Article @shareable
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
              title: String
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              article: Article @shareable @null
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
              description: String
            }
            """);

        using var server3 = CreateSourceSchema(
            "c",
            """
            type Query {
              byId(id: ID!): Resource @lookup @internal
              ping: String
            }

            interface Resource {
              id: ID!
            }

            type Article implements Resource @key(fields: "id") {
              id: ID! @shareable
              text: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2),
            ("c", server3)
        ],
        includeOperationPlan: false);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              article {
                title
                description
              }
            }
            """,
            onError: onError);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "article": {
                  "title": "Article: QXJ0aWNsZTozMzYwMjE1NjA5",
                  "description": null
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Lookup_Should_ResolveInterfaceField_When_ParentInterfaceProvidesLookup()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              content: Content
            }

            interface Content {
              id: ID!
            }

            type Video implements Content @key(fields: "id") {
              id: ID! @shareable
            }

            type Article implements Content @key(fields: "id") {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface Content implements Node {
              id: ID!
              title: String!
            }

            type Video implements Node & Content @key(fields: "id") {
              id: ID! @shareable
              title: String!
            }

            type Article implements Node & Content @key(fields: "id") {
              id: ID! @shareable
              title: String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              content {
                id
                title
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_PreserveTypeName_When_ParentInterfaceLookupReturnsNull(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              content: Content
            }

            interface Content {
              id: ID!
            }

            type Video implements Content @key(fields: "id") {
              id: ID! @shareable
            }

            type Article implements Content @key(fields: "id") {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable @null
            }

            interface Node {
              id: ID!
            }

            interface Content implements Node {
              id: ID!
              title: String
            }

            type Video implements Node & Content @key(fields: "id") {
              id: ID! @shareable
              title: String
            }

            type Article implements Node & Content @key(fields: "id") {
              id: ID! @shareable
              title: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2)
        ],
        includeOperationPlan: false);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              content {
                id
                __typename
                title
              }
            }
            """,
            onError: onError);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "content": {
                  "id": "VmlkZW86MjA1ODMyNzc4",
                  "__typename": "Video",
                  "title": null
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Lookup_Should_PreserveAliasedField_When_NullLookupSelectsAliasOnAnotherType(
        ErrorHandlingMode onError)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            """
            type Query {
              content: Content
            }

            interface Content {
              id: ID!
            }

            type Article implements Content @key(fields: "id") {
              id: ID! @shareable
            }

            type Video implements Content @key(fields: "id") {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "b",
            """
            type Query {
              lookup(id: ID!): Resource @lookup @internal @null
              pingB: String
            }

            interface Resource {
              id: ID!
            }

            interface Content implements Resource {
              id: ID!
              title: String
            }

            type Article implements Resource & Content @key(fields: "id") {
              id: ID! @shareable
              title: String
            }

            type Video implements Resource & Content @key(fields: "id") {
              duration: String!
              id: ID! @shareable
              title: String
            }
            """);

        using var server3 = CreateSourceSchema(
            "c",
            """
            type Query {
              articleById(id: ID!): Article @lookup @internal
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
              label(title: String @require(field: "title")): String!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("a", server1),
            ("b", server2),
            ("c", server3)
        ],
        includeOperationPlan: false);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              content {
                id
                title
                ... on Video { value: duration }
                ... on Article { value: label }
              }
            }
            """,
            onError: onError);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "content": {
                  "id": "QXJ0aWNsZToyMDU4MzI3Nzg=",
                  "title": null,
                  "value": "Article: QXJ0aWNsZToyMDU4MzI3Nzg="
                }
              }
            }
            """);
    }

    public static class NestedLookups
    {
        public static class SourceSchema1
        {
            public record Book([property: ID] int Id, string Title, [property: Shareable] Author Author);

            [EntityKey("id")]
            public record Author([property: ID] int Id);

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

                public IEnumerable<Book> GetBooks()
                    => _books.Values;
            }
        }

        public static class SourceSchema2
        {
            public record Author([property: ID] int Id, string Name);

            public class Query
            {
                [Internal]
                public InternalLookups Lookups { get; } = new();
            }

            [Internal]
            public class InternalLookups
            {
                private readonly OrderedDictionary<int, Author> _authors = new()
                {
                    [1] = new Author(1, "Jon Skeet"),
                    [2] = new Author(2, "JRR Tolkien")
                };

                [Lookup]
                public Author? GetAuthorById([ID] int id)
                    => _authors[id];
            }

            public record Book([property: ID] int Id, [property: Shareable] Author Author)
            {
                public string IdAndTitle([Require] string title)
                    => $"{Id} - {title}";
            }
        }
    }

    public static class OneOfLookups
    {
        public static class SourceSchema1
        {
            public record Book([property: ID] int Id, string Title, [property: Shareable] Author Author);

            [EntityKey("id")]
            public record Author([property: ID] int Id);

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

                public IEnumerable<Book> GetBooks()
                    => _books.Values;
            }
        }

        public static class SourceSchema2
        {
            public record Author([property: ID] int Id, string Name);

            public class Query
            {
                [Internal]
                public InternalLookups Lookups { get; } = new();
            }

            [Internal]
            public class InternalLookups
            {
                private readonly OrderedDictionary<int, Author> _authors = new()
                {
                    [1] = new Author(1, "Jon Skeet"),
                    [2] = new Author(2, "JRR Tolkien")
                };

                [Lookup, Internal]
                public Author? GetAuthor([Is("{ id } | { name }")] AuthorByInput by)
                {
                    if (by.Id is not null)
                    {
                        return _authors[by.Id.Value];
                    }

                    return _authors.Values.First(a => a.Name == by.Name);
                }
            }

            public record Book([property: ID] int Id, [property: Shareable] Author Author)
            {
                public string IdAndTitle([Require] string title)
                    => $"{Id} - {title}";
            }

            [OneOf]
            public record AuthorByInput([property: ID] int? Id, string? Name);
        }

        public static class SourceSchema3
        {
            public class Query
            {
                public Author GetTopAuthor()
                    => new("Jon Skeet");
            }

            public record Author([property: Shareable] string Name);
        }
    }

    public static class NullLookup
    {
        public static class SourceSchema1
        {
            public record Resource(int Id, [property: Shareable] File DisplayImage);

            [EntityKey("originId")]
            public record File(int OriginId);

            public class Query
            {
                public IEnumerable<Resource> GetResources()
                    => [new Resource(1, new File(42))];
            }
        }

        public static class SourceSchema2
        {
            public record File(int OriginId, string Id);

            public class Query
            {
                [Lookup]
                [Internal]
                public File? GetFileByOriginId(int originId)
                    => null;
            }
        }
    }

    public static class NullableNullLookup
    {
        public enum FileOrigin
        {
            Internal,
            External
        }

        public static class SourceSchema1
        {
            public record Resource(int Id, File? DisplayImage);

            [EntityKey("originId origin")]
            public record File(Guid OriginId, FileOrigin Origin);

            public class Query
            {
                public IEnumerable<Resource> GetResources()
                    => [new Resource(1, new File(Guid.Empty, FileOrigin.External))];
            }
        }

        public static class SourceSchema2
        {
            public record File(Guid OriginId, FileOrigin Origin, string Id);

            public class Query
            {
                [Lookup]
                [Internal]
                public File? GetFileByOriginIdAndOrigin(Guid originId, FileOrigin origin)
                    => null;
            }
        }
    }
}
