using HotChocolate.Execution;
using HotChocolate.Fusion.Options;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HotChocolate.Fusion;

public sealed class InMemoryConnectorTests
{
    [Fact]
    public void ModifyInMemoryCompositionOptions_Should_ConfigureSchemaComposerOptions()
    {
        // arrange
        var services = new ServiceCollection();

        services.AddGraphQLGateway()
            .ModifyInMemoryCompositionOptions(
                options => options.ApolloFederationCompatibility.AllowNonResolvableInterfaceObjects = true);

        using var serviceProvider = services.BuildServiceProvider();

        // act
        var options = serviceProvider.GetRequiredService<IOptions<SchemaComposerOptions>>().Value;

        // assert
        Assert.True(options.ApolloFederationCompatibility.AllowNonResolvableInterfaceObjects);
    }

    [Fact]
    public async Task Execute_Should_ReturnData_When_SingleInMemorySchema()
    {
        // arrange
        var services = new ServiceCollection();

        services.AddGraphQL("products")
            .AddQueryType<SingleSchema.Query>()
            .AddSourceSchemaDefaults();

        services.AddGraphQLGateway()
            .AddInMemorySchema("products");

        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Execute_Should_ReturnComposedData_When_TwoInMemorySchemas()
    {
        // arrange
        var services = new ServiceCollection();

        services.AddGraphQL("products")
            .AddQueryType<TwoSchemas.ProductsSchema.Query>()
            .AddSourceSchemaDefaults();

        services.AddGraphQL("reviews")
            .AddQueryType<TwoSchemas.ReviewsSchema.Query>()
            .AddSourceSchemaDefaults();

        services.AddGraphQLGateway()
            .AddInMemorySchema("products")
            .AddInMemorySchema("reviews");

        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Execute_Should_ReturnProductAndReviews_When_CrossSchemaLookup()
    {
        // arrange
        var services = new ServiceCollection();

        services.AddGraphQL("products")
            .AddQueryType<CrossSchema.ProductsSchema.Query>()
            .AddSourceSchemaDefaults();

        services.AddGraphQL("reviews")
            .AddQueryType<CrossSchema.ReviewsSchema.Query>()
            .AddSourceSchemaDefaults();

        services.AddGraphQLGateway()
            .ModifyInMemoryCompositionOptions(o => o.Merger.DefaultListSize = 1)
            .AddInMemorySchema("products")
            .AddInMemorySchema("reviews");

        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              products {
                id
                name
                reviews {
                  body
                  stars
                }
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Execute_Should_ReturnReviews_When_BatchedLookupsHaveMultipleVariableSets()
    {
        // arrange
        var services = new ServiceCollection();

        services.AddGraphQL("catalog")
            .AddQueryType<BatchedLookups.CatalogSchema.Query>()
            .AddSourceSchemaDefaults();

        services.AddGraphQL("reviews")
            .AddQueryType<BatchedLookups.ReviewsSchema.Query>()
            .AddSourceSchemaDefaults();

        services.AddGraphQLGateway()
            .ModifyInMemoryCompositionOptions(o => o.Merger.DefaultListSize = 1)
            .AddInMemorySchema("catalog")
            .AddInMemorySchema("reviews");

        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              users {
                id
                reviews {
                  body
                }
              }
              products {
                id
                reviews {
                  body
                }
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchMarkdownSnapshot();
    }

    private static class SingleSchema
    {
        public sealed class Query
        {
            [Lookup]
            public Product? GetProductById(int id)
                => id is >= 1 and <= 3
                    ? new Product(id, $"Product {id}")
                    : null;
        }

        [EntityKey("id")]
        public sealed record Product(int Id, string Name);
    }

    private static class TwoSchemas
    {
        public static class ProductsSchema
        {
            public sealed class Query
            {
                [Lookup]
                public Product? GetProductById(int id)
                    => id is >= 1 and <= 3
                        ? new Product(id, $"Product {id}")
                        : null;
            }

            [EntityKey("id")]
            public sealed record Product(int Id, string Name);
        }

        public static class ReviewsSchema
        {
            public sealed class Query
            {
                [Lookup]
                [Internal]
                public Product? GetProductById(int id)
                    => id is >= 1 and <= 3
                        ? new Product(id)
                        : null;
            }

            [EntityKey("id")]
            [GraphQLName("Product")]
            public sealed record Product(int Id);
        }
    }

    private static class CrossSchema
    {
        public static class ProductsSchema
        {
            public sealed class Query
            {
                public IEnumerable<Product> GetProducts()
                    =>
                    [
                        new Product(1, "Product A"),
                        new Product(2, "Product B")
                    ];

                [Lookup]
                [Internal]
                public Product? GetProductById(int id)
                    => id switch
                    {
                        1 => new Product(1, "Product A"),
                        2 => new Product(2, "Product B"),
                        _ => null
                    };
            }

            [EntityKey("id")]
            public sealed record Product(int Id, string Name);
        }

        public static class ReviewsSchema
        {
            public sealed class Query
            {
                [Lookup]
                [Internal]
                public Product? GetProductById(int id)
                    => id is >= 1 and <= 2
                        ? new Product(id)
                        : null;
            }

            [EntityKey("id")]
            [GraphQLName("Product")]
            public sealed record Product(int Id)
            {
                public IEnumerable<Review> GetReviews()
                    =>
                    [
                        new Review(1, "Great product!", 5),
                        new Review(2, "Not bad", 3)
                    ];
            }

            public sealed record Review(int Id, string Body, int Stars);
        }
    }

    private static class BatchedLookups
    {
        public static class CatalogSchema
        {
            public sealed class Query
            {
                public IEnumerable<User> GetUsers() => [new User(1), new User(2)];

                public IEnumerable<Product> GetProducts() => [new Product(1), new Product(2)];
            }

            [EntityKey("id")]
            public sealed record User(int Id);

            [EntityKey("id")]
            public sealed record Product(int Id);
        }

        public static class ReviewsSchema
        {
            public sealed class Query
            {
                [Lookup]
                [Internal]
                public User GetUserById(int id) => new(id);

                [Lookup]
                [Internal]
                public Product GetProductById(int id) => new(id);
            }

            [EntityKey("id")]
            [GraphQLName("User")]
            public sealed record User(int Id)
            {
                public IEnumerable<Review> GetReviews() => [new Review($"Review by user {Id}")];
            }

            [EntityKey("id")]
            [GraphQLName("Product")]
            public sealed record Product(int Id)
            {
                public IEnumerable<Review> GetReviews() => [new Review($"Review of product {Id}")];
            }

            public sealed record Review(string Body);
        }
    }
}
