using HotChocolate.Transport;
using HotChocolate.Transport.Http;

namespace HotChocolate.Fusion;

public sealed class ConditionalTests : FusionTestBase
{
    #region Shared Path

    [Fact]
    public async Task SharedPath_Skip_On_Entry_Field()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              fieldA: String!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              fieldB: String!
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
            query testQuery($skip: Boolean!) {
              viewer @skip(if: $skip) {
                fieldA
                fieldB
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task SharedPath_Multiple_Skip_Levels_Around_Entry_Field()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              fieldA: String!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              fieldB: String!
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
            query testQuery($skip1: Boolean!, $skip2: Boolean!) {
              ... @skip(if: $skip1) {
                ... @skip(if: $skip2) {
                  viewer  {
                    fieldA
                    fieldB
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip1"] = true, ["skip2"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task SharedPath_Skip_On_Field_Below_Entry_Field()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              fieldA: String!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              fieldB: String!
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
            query testQuery($skip: Boolean!) {
              viewer  {
                fieldA
                fieldB @skip(if: $skip)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task SharedPath_Multiple_Skip_Levels_Around_Fields_Below_Entry_Field()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              fieldA: String!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              fieldB: String!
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
            query testQuery($skip1: Boolean!, $skip2: Boolean!) {
              viewer {
                ... @skip(if: $skip1) {
                  ... @skip(if: $skip2) {
                    fieldA
                    fieldB
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip1"] = true, ["skip2"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    #endregion

    #region Root

    [Fact]
    public async Task Root_Skip_On_Field()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") @skip(if: $skip) {
                name
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Field_Statically_Skipped()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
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
            query testQuery {
              productBySlug(slug: "product") @skip(if: true) {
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
    public async Task All_Selections_On_A_Field_Statically_Skipped()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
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
            query testQuery {
              productBySlug(slug: "product") {
                name @skip(if: true)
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
    public async Task Root_Skip_Around_Fields_Of_Same_Source_Schema()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
              viewer: Viewer
            }

            type Product {
              id: ID!
              name: String!
            }

            type Viewer {
              name: String!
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
            query testQuery($skip: Boolean!) {
              ... @skip(if: $skip) {
                productBySlug(slug: "product") {
                  name
                }
                viewer {
                  name
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Skip_Around_Fields_From_Different_Source_Schemas()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              viewer: Viewer
            }

            type Viewer {
              name: String!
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
            query testQuery($skip: Boolean!) {
              ... @skip(if: $skip) {
                productBySlug(slug: "product") {
                  name
                }
                viewer {
                  name
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Skip_Only_On_Some_Fields_Of_Same_Source_Schema()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
              viewer: Viewer
            }

            type Product {
              id: ID!
              name: String!
            }

            type Viewer {
              name: String!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") @skip(if: $skip) {
                name
              }
              viewer {
                name
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Skip_Only_On_Some_Fields_From_Different_Source_Schemas()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              viewer: Viewer
            }

            type Viewer {
              name: String!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") @skip(if: $skip) {
                name
              }
              viewer {
                name
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Multiple_Skip_Levels_Around_Fields_From_Different_Source_Schemas()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              viewer: Viewer
            }

            type Viewer {
              name: String!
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
            query testQuery($skip1: Boolean!, $skip2: Boolean!) {
              ... @skip(if: $skip1) {
                ... @skip(if: $skip2) {
                  productBySlug(slug: "product") {
                    name
                  }
                  viewer {
                    name
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip1"] = true, ["skip2"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Fields_Of_Same_Source_Schema_With_Differing_Conditions_Are_Fetched()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              a: String
              b: String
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
            query testQuery($f: Boolean!) {
              a @skip(if: $f)
              b @include(if: $f)
            }
            """,
            variables: new Dictionary<string, object?> { ["f"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Fields_With_Conditions_On_Different_Variables_Are_Fetched()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              x: String
              y: String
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
            query testQuery($a: Boolean!, $b: Boolean!) {
              x @skip(if: $a)
              y @include(if: $b)
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = false });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Common_Condition_Is_Hoisted_And_Other_Condition_Stays_Inline()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              a: String
              b: String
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
            query testQuery($s: Boolean!, $x: Boolean!) {
              a @skip(if: $s) @include(if: $x)
              b @skip(if: $s)
            }
            """,
            variables: new Dictionary<string, object?> { ["s"] = false, ["x"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Condition_On_Subset_Of_Fields_Is_Not_Hoisted()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              a: String
              b: String
              c: String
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
            query testQuery($s: Boolean!, $x: Boolean!) {
              a @skip(if: $s)
              b @skip(if: $s)
              c @include(if: $x)
            }
            """,
            variables: new Dictionary<string, object?> { ["s"] = false, ["x"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Root_Fields_In_Fragment_With_Differing_Conditions_Are_Fetched()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              a: String
              b: String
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
            query testQuery($s: Boolean!, $x: Boolean!, $y: Boolean!) {
              ... @skip(if: $s) {
                a @include(if: $x)
                b @include(if: $y)
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["s"] = false,
                ["x"] = true,
                ["y"] = false
            });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    #endregion

    #region Lookup

    [Fact]
    public async Task Lookup_Skip_On_Parent_Field_Of_Field_Fetched_Through_Lookup()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              review: Review
            }

            type Review @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              reviewById(id: ID!): Review @lookup
            }

            type Review {
              id: ID!
              title: String!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") {
                name
                review @skip(if: $skip) {
                  title
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Skip_Around_Fields_Fetched_Through_Lookup()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              review: Review
            }

            type Review @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              reviewById(id: ID!): Review @lookup
            }

            type Review {
              id: ID!
              title: String!
              rating: Int!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") {
                name
                review {
                  ... @skip(if: $skip) {
                    title
                    rating
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Multiple_Skip_Levels_Around_Fields_Fetched_Through_Lookup()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              review: Review
            }

            type Review @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              reviewById(id: ID!): Review @lookup
            }

            type Review {
              id: ID!
              title: String!
              rating: Int!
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
            query testQuery($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "product") {
                name
                review {
                  ... @skip(if: $skip1) {
                    ... @skip(if: $skip2) {
                      title
                      rating
                    }
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip1"] = true, ["skip2"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Multiple_Skip_Levels_Around_Fields_Fetched_Through_Lookup_And_On_Same_Source_Schema()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
              reviewById(id: ID!): Review @lookup @shareable
            }

            type Product {
              id: ID!
              name: String!
              review: Review
            }

            type Review {
              id: ID!
              author: String!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              reviewById(id: ID!): Review @lookup @shareable
            }

            type Review {
              id: ID!
              title: String!
              rating: Int!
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
            query testQuery($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "product") {
                name
                review {
                  ... @skip(if: $skip1) {
                    ... @skip(if: $skip2) {
                      title
                      author
                      rating
                    }
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip1"] = true, ["skip2"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Skip_On_Field_Fetched_Through_Lookup()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              review: Review
            }

            type Review @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              reviewById(id: ID!): Review @lookup
            }

            type Review {
              id: ID!
              title: String!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") {
                name
                review {
                  title @skip(if: $skip)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Skip_Only_On_Some_Fields_Fetched_Through_Lookup()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              review: Review
            }

            type Review @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              reviewById(id: ID!): Review @lookup
            }

            type Review {
              id: ID!
              title: String!
              rating: Int!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") {
                name
                review {
                  title @skip(if: $skip)
                  rating
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Fields_With_Differing_Conditions_Are_Fetched()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($f: Boolean!) {
              thing {
                delta @skip(if: $f)
                epsilon @include(if: $f)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["f"] = false });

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
    public async Task Lookup_Should_SendRequestWithoutConditionAlternatives_When_SkipAndIncludeUseSameVariable(
        bool f)
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($f: Boolean!) {
              thing {
                delta @skip(if: $f)
                epsilon @include(if: $f)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["f"] = f });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: f.ToString());
    }

    [Fact]
    public async Task Lookup_With_Path_And_Common_Condition_Is_Hoisted()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              lookups: Lookups!
            }

            type Lookups {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($s: Boolean!, $x: Boolean!) {
              thing {
                delta @skip(if: $s) @include(if: $x)
                epsilon @skip(if: $s)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["s"] = false, ["x"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_With_Path_And_Differing_Conditions_Are_Fetched()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              lookups: Lookups!
            }

            type Lookups {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($f: Boolean!) {
              thing {
                delta @skip(if: $f)
                epsilon @include(if: $f)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["f"] = false });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Should_NotSendRequest_When_SkipAndIncludeOnDifferentVariablesAreOff()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($skipDelta: Boolean!, $includeEpsilon: Boolean!) {
              thing {
                id
                delta @skip(if: $skipDelta)
                epsilon @include(if: $includeEpsilon)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skipDelta"] = true, ["includeEpsilon"] = false });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Should_NotSendRequest_When_TwoSkipsOnDifferentVariablesAreTrue()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($skipDelta: Boolean!, $skipEpsilon: Boolean!) {
              thing {
                id
                delta @skip(if: $skipDelta)
                epsilon @skip(if: $skipEpsilon)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skipDelta"] = true, ["skipEpsilon"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Should_SendRequestOnce_When_OneOfTwoSkipsOnDifferentVariablesIsFalse()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($skipDelta: Boolean!, $skipEpsilon: Boolean!) {
              thing {
                id
                delta @skip(if: $skipDelta)
                epsilon @skip(if: $skipEpsilon)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skipDelta"] = true, ["skipEpsilon"] = false });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Should_AlwaysSendRequest_When_OtherFieldOfSourceSchemaIsUnconditional()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($skipDelta: Boolean!) {
              thing {
                id
                delta @skip(if: $skipDelta)
                epsilon
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skipDelta"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Should_NotSendBatchedRequest_When_AliasedEntitiesHaveSkipsOnDifferentVariablesThatAreTrue()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($skipDelta: Boolean!, $skipEpsilon: Boolean!) {
              first: thing {
                id
                delta @skip(if: $skipDelta)
                epsilon @skip(if: $skipEpsilon)
              }
              second: thing {
                id
                delta @skip(if: $skipDelta)
                epsilon @skip(if: $skipEpsilon)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skipDelta"] = true, ["skipEpsilon"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Should_SendOnlyRunningOperation_When_OneBatchedOperationIsSkippedByAlternatives()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              thing: Thing
            }

            type Thing @key(fields: "id") {
              id: Int!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              thingById(id: Int!): Thing @lookup
            }

            type Thing {
              id: Int!
              delta: Int!
              epsilon: Int!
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
            query testQuery($a: Boolean!, $b: Boolean!, $c: Boolean!, $d: Boolean!) {
              first: thing {
                id
                delta @skip(if: $a)
                epsilon @skip(if: $b)
              }
              second: thing {
                id
                delta @skip(if: $c)
                epsilon @skip(if: $d)
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["a"] = true,
                ["b"] = true,
                ["c"] = true,
                ["d"] = false
            });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    #endregion

    #region Require

    [Fact]
    public async Task Lookup_Skip_On_Field_With_Requirement()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              productById(id: ID!): Product @lookup @shareable
            }

            type Product {
              id: ID!
              size: Int!
            }
            """);

        using var server3 = CreateSourceSchema(
            "C",
            """
            type Query {
              productById(id: ID!): Product @lookup @shareable
            }

            type Product {
              id: ID!
              dimension(size: Int! @require(field: "size")): String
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") {
                dimension @skip(if: $skip)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Skip_Around_Field_With_Requirement_With_Other_Field()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product @key(fields: "id") {
              id: ID!
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              productById(id: ID!): Product @lookup @shareable
            }

            type Product {
              id: ID!
              size: Int!
            }
            """);

        using var server3 = CreateSourceSchema(
            "C",
            """
            type Query {
              productById(id: ID!): Product @lookup @shareable
            }

            type Product {
              id: ID!
              dimension(size: Int! @require(field: "size")): String
              price: Int!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") {
                ... @skip(if: $skip) {
                  dimension
                  price
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Lookup_Skip_Not_Only_On_Field_With_Requirement()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID! @shareable
            }
            """);

        using var server2 = CreateSourceSchema(
            "B",
            """
            type Query {
              productById(id: ID!): Product @lookup @shareable
            }

            type Product {
              id: ID!
              size: Int!
            }
            """);

        using var server3 = CreateSourceSchema(
            "C",
            """
            type Query {
              productById(id: ID!): Product @lookup @shareable
            }

            type Product {
              id: ID!
              dimension(size: Int! @require(field: "size")): String
              price: Int!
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
            query testQuery($skip: Boolean!) {
              productBySlug(slug: "product") {
                dimension @skip(if: $skip)
                price
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    #endregion

    #region node field

    [Fact]
    public async Task NodeField_Skip_On_NodeField()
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
              title: String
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") @skip(if: $skip) {
                __typename
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_Around_NodeField()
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
              title: String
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
            query testQuery($skip: Boolean!) {
              ... @skip(if: $skip) {
                # We need another selection here or our rewriter
                # would (correctly) pull the skip down on the node field.
                __typename
                # Discussion:1
                node(id: "RGlzY3Vzc2lvbjox") {
                  __typename
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Multiple_Skip_Levels_Around_NodeField()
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
              title: String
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
            query testQuery($skip1: Boolean!, $skip2: Boolean!) {
              ... @skip(if: $skip1) {
                ... @skip(if: $skip2) {
                  # We need another selection here or our rewriter
                  # would (correctly) pull the skip down on the node field.
                  __typename
                  # Discussion:1
                  node(id: "RGlzY3Vzc2lvbjox") {
                    __typename
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip1"] = true, ["skip2"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_On_Shared_Selection()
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
              title: String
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

            type Author implements Node {
              id: ID!
              username: String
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                id @skip(if: $skip)
                ... on Discussion {
                  title
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_Around_Shared_Selections()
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
              title: String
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

            type Author implements Node {
              id: ID!
              username: String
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... @skip(if: $skip) {
                  id
                }
                ... on Discussion {
                  title
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_On_Selection_In_Type_Refinement()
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
              title: String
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                __typename
                ... on Discussion {
                  title @skip(if: $skip)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_On_Type_Refinement()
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
              title: String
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                __typename
                ... on Discussion @skip(if: $skip) {
                  title
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_Around_Multiple_Type_Refinements()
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
              title: String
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

            type Author implements Node {
              id: ID!
              username: String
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... @skip(if: $skip) {
                  ... on Discussion {
                    title
                  }
                  ... on Author {
                    username
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_On_Interface_Type_Refinement()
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
              title: String
              viewerCanVote: Boolean!
            }

            type Author implements Node & Votable {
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... on Votable @skip(if: $skip) {
                  viewerCanVote
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_Around_Interface_Type_Refinement()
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
              title: String
              viewerCanVote: Boolean!
            }

            type Author implements Node & Votable {
              id: ID!
              username: String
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... @skip(if: $skip) {
                  ... on Votable  {
                    viewerCanVote
                  }
                  __typename
                }
                ... on Discussion {
                  title
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_On_Interface_Selection()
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
              title: String
              author: Author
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... on Authorable    {
                  author @skip(if: $skip) {
                    username
                  }
                }
                ... on Discussion {
                  title
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task NodeField_Skip_On_Interface_Selection_Type_Refinement_With_Same_Unskipped_Selection()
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
            query testQuery($skip: Boolean!) {
              # Discussion:1
              node(id: "RGlzY3Vzc2lvbjox") {
                ... on Authorable {
                  author @skip(if: $skip) {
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
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    #endregion

    #region Introspection

    [Fact]
    public async Task Introspection_Skip_On_Field()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              field: String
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
            query testQuery($skip: Boolean!) {
              __typename @skip(if: $skip)
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Introspection_Skip_Around_Field()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              field: String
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
            query testQuery($skip: Boolean!) {
              ... @skip(if: $skip) {
                __typename
                __type(name: "Query") {
                  name
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    #endregion

    [Fact]
    public async Task Interface_Field_With_Type_Refinement_Under_Skip()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              abstractTypes: [Votable]
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface Votable @key(fields: "id") {
              id: ID!
            }

            type Discussion implements Votable & Node @key(fields: "id") {
              id: ID!
            }

            type Author implements Votable & Node @key(fields: "id") {
              id: ID!
            }
            """);

        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface Votable @key(fields: "id") {
              id: ID!
              upvotes: Int!
              score: Int!
            }

            type Discussion implements Votable & Node @key(fields: "id") {
              id: ID!
              upvotes: Int!
              score: Int!
            }
            """);

        using var serverC = CreateSourceSchema(
            "C",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              authorById(id: ID!): Author @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface Votable @key(fields: "id") {
              id: ID!
              upvotes: Int!
              score: Int!
            }

            type Author implements Votable & Node @key(fields: "id") {
              id: ID!
              upvotes: Int!
              score: Int!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB),
            ("C", serverC)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              abstractTypes {
                upvotes
                ... on Discussion {
                  score
                }
                ... @skip(if: $skip1) {
                  ... @skip(if: $skip2) {
                    ... on Author {
                      score
                    }
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip1"] = true, ["skip2"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Interface_Field_With_Type_Refinement_Under_Nested_Skip()
    {
        // arrange
        using var serverA = CreateSourceSchema(
            "A",
            """
            type Query {
              abstractTypes: [Votable]
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface Votable @key(fields: "id") {
              id: ID!
            }

            type Discussion implements Votable & Node @key(fields: "id") {
              id: ID!
            }

            type Author implements Votable & Node @key(fields: "id") {
              id: ID!
            }
            """);

        using var serverB = CreateSourceSchema(
            "B",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              discussionById(id: ID!): Discussion @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface Votable @key(fields: "id") {
              id: ID!
              upvotes: Int!
              score: Int!
            }

            type Discussion implements Votable & Node @key(fields: "id") {
              id: ID!
              upvotes: Int!
              score: Int!
            }
            """);

        using var serverC = CreateSourceSchema(
            "C",
            """
            type Query {
              node(id: ID!): Node @lookup @shareable
              authorById(id: ID!): Author @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            interface Votable @key(fields: "id") {
              id: ID!
              upvotes: Int!
              score: Int!
            }

            type Author implements Votable & Node @key(fields: "id") {
              id: ID!
              upvotes: Int!
              score: Int!
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB),
            ("C", serverC)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              abstractTypes {
                ... on Discussion {
                  score
                }
                ... @skip(if: $skip1) {
                  upvotes
                  ... on Author @skip(if: $skip2) {
                    score
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["skip1"] = false, ["skip2"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }
}
