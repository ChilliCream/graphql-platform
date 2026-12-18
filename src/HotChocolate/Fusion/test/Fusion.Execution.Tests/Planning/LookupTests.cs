namespace HotChocolate.Fusion.Planning;

public sealed class LookupTests : FusionTestBase
{
    [Fact]
    public void GetPossibleLookups_Should_PreserveSourceOrder_When_AbstractTypesProvideLookups()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              articleById(id: ID!): Article @lookup
            }

            type Article @key(fields: "id") {
              id: ID! @shareable
            }
            """,
            """
            # name: b
            type Query {
              contentById(id: ID!): Content @lookup
              resourceById(id: ID!): Resource @lookup
            }

            type Article implements Resource @key(fields: "id") {
              id: ID! @shareable
            }

            interface Resource {
              id: ID!
            }

            union Content = Article
            """);
        var article = schema.Types["Article"];

        // act
        var all = schema.GetPossibleLookups(article);
        var fromB = schema.GetPossibleLookups(article, "b");

        // assert
        Assert.Equal(
            ["articleById", "resourceById", "contentById"],
            all.Select(lookup => lookup.FieldName));
        Assert.Equal(["resourceById", "contentById"], fromB.Select(lookup => lookup.FieldName));
    }

    [Fact]
    public void Nested_Lookup()
    {
        // arrange
        var schema = ComposeSchema(
            """"
            schema {
              query: Query
            }

            type Query {
              products: [Product]
            }

            type Brand @key(fields: "id") {
              id: Int!
            }

            type Product @key(fields: "id") {
              id: Int!
              name: String!
              brand: Brand
            }
            """",
            """"
            schema {
              query: Query
            }

            type Query {
              lookups : InternalLookups! @internal
            }

            type InternalLookups @internal {
              brandById(id: Int!): Brand! @lookup
            }

            type Brand @key(fields: "id") {
              id: Int!
              name: String!
            }
            """");

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              products {
                brand { name }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Require_Inaccessible_Data()
    {
        // arrange
        var schema = ComposeSchema(
            """"
            schema {
              query: Query
            }

            type Query {
              products: [Product]
            }

            type Brand @key(fields: "id") {
              id: Int! @inaccessible
            }

            type Product @key(fields: "id") {
              id: Int!
              name: String!
              brand: Brand
            }
            """",
            """"
            schema {
              query: Query
            }

            type Query {
              brandById(id: Int!): Brand! @lookup @internal
            }

            type Brand @key(fields: "id") {
              id: Int!
              name: String!
            }
            """");

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              products {
                brand { name }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
        schema.MatchSnapshot();
    }
}
