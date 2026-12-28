using HotChocolate.Fusion.Options;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class LookupKeyPathTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ReadLookupKeyFromFieldOfResponseName_When_AliasSelectsSameFieldFirst()
    {
        // arrange
        using var products = CreateSourceSchema(
            "products",
            b => b
                .AddQueryType<ProductsSchema.Query>()
                .ModifyOptions(o => o.InferKeysFromLookups = false));
        using var link = CreateSourceSchema(
            "link",
            b => b
                .AddQueryType<LinkSchema.Query>()
                .ModifyOptions(o => o.InferKeysFromLookups = false));
        using var list = CreateSourceSchema(
            "list",
            b => b
                .AddQueryType<ListSchema.Query>()
                .ModifyOptions(o => o.InferKeysFromLookups = false));
        using var tag = CreateSourceSchema(
            "tag",
            b => b
                .AddQueryType<TagSchema.Query>()
                .ModifyOptions(o => o.InferKeysFromLookups = false));
        using var alt = CreateSourceSchema(
            "alt",
            b => b
                .AddQueryType<AltSchema.Query>()
                .ModifyOptions(o => o.InferKeysFromLookups = false));

        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("products", products),
                ("link", link),
                ("list", list),
                ("tag", tag),
                ("alt", alt)
            ],
            includeOperationPlan: false,
            configureComposerOptions: options =>
            {
                foreach (var name in new[] { "products", "link", "list", "tag", "alt" })
                {
                    options.SourceSchemas[name] = new SourceSchemaOptions
                    {
                        Preprocessor = { InferKeysFromLookups = false }
                    };
                }
            });

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        using var result = await client.PostAsync(
            new OperationRequest(
                """
                {
                  b: topProducts(first: 1) {
                    products {
                      id
                    }
                    chosen
                  }
                  topProducts(first: 2) {
                    products {
                      id
                    }
                    selected {
                      id
                    }
                  }
                }
                """),
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "b": {
                  "products": [
                    {
                      "id": "1"
                    }
                  ],
                  "chosen": "1 extra-1-badge"
                },
                "topProducts": {
                  "products": [
                    {
                      "id": "1"
                    },
                    {
                      "id": "2"
                    }
                  ],
                  "selected": {
                    "id": "2"
                  }
                }
              }
            }
            """);
    }

    public static class ProductsSchema
    {
        public class Query
        {
            [Shareable]
            public ProductList GetTopProducts(int first)
                => new(Enumerable.Range(1, first).Select(id => new Product(id)).ToArray());
        }

        public record ProductList([property: Shareable] Product[] Products)
        {
            public string GetBadge([Require("extra")] string extra) => $"{extra}-badge";
        }

        [EntityKey("id")]
        public record Product([property: ID] int Id);
    }

    public static class LinkSchema
    {
        public class Query
        {
            [Lookup, Internal]
            public Product? GetProductById([ID] int id) => new(id, $"p{id}");
        }

        [EntityKey("id")]
        public record Product([property: ID] int Id, [property: Shareable] string Pid);
    }

    public static class ListSchema
    {
        public class Query
        {
            // The selected product is the last product of the key.
            [Lookup, Internal]
            public ProductList? GetProductListByProducts(
                [Is("{ products: products[{ id pid }] }")] ProductListInput key)
                => new(
                    key.Products.Select(p => new Product(p.Id, p.Pid)).ToArray(),
                    key.Products.Select(p => new Product(p.Id, p.Pid)).LastOrDefault());
        }

        public record ProductList(
            [property: Shareable] Product[] Products,
            [property: Shareable] Product? Selected);

        [EntityKey("id pid")]
        public record Product([property: ID] int Id, [property: Shareable] string Pid);

        public record ProductListInput(ProductListInputProducts[] Products);

        [GraphQLName("ProductListInput_Products")]
        public record ProductListInputProducts([property: ID] int Id, string Pid);
    }

    public static class TagSchema
    {
        public class Query
        {
            [Lookup, Internal]
            public ProductList? GetProductListByKey(
                [Is("{ products: products[{ id }], badge: badge }")] TagKeyInput key)
                => new($"{string.Join(",", key.Products.Select(p => p.Id))} {key.Badge}");
        }

        public record ProductList(string Chosen);

        public record TagKeyInput(TagKeyInputProducts[] Products, string? Badge);

        [GraphQLName("TagKeyInput_Products")]
        public record TagKeyInputProducts([property: ID] int Id);
    }

    public static class AltSchema
    {
        public class Query
        {
            [Shareable]
            public ProductList GetTopProducts(int first) => new($"extra-{first}");
        }

        public record ProductList(string Extra);
    }
}
