using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedFieldTests : FusionTestBase
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Require_Should_ReadProvidedFieldWithParent_When_ListOrderChangesBetweenCalls()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  shippingCost
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReadProvidedFieldOnce_When_TwoFieldsRequireIt()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  shippingCost
                  handlingFee
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReadOnlyOtherFieldThroughLookup_When_OneRequiredFieldIsProvided()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  label
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReadNestedFieldWithParent_When_ProvidesHasNestedSelection()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                measuredItem {
                  packagingCost
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_SendMutationOnce_When_ItReadsProvidedField()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createOrders {
                item {
                  shippingCost
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_UseLookup_When_ParentFieldDoesNotProvideRequiredField()
    {
        // arrange
        // replacement provides nothing and measuredItem provides another field.
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                item {
                  shippingCost
                }
                replacement {
                  shippingCost
                }
                measuredItem {
                  shippingCost
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_KeepOtherFields_When_RequiringFieldIsConditional(bool withCost)
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query ($withCost: Boolean!) {
              orders {
                item {
                  name
                  shippingCost @include(if: $withCost)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["withCost"] = withCost });

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: withCost ? "True" : "False");
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReadProvidedFieldOfOneType_When_ParentFieldReturnsInterface()
    {
        // arrange
        var orderList = new Orders.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                media {
                  sku
                  ... on Book {
                    bookCost
                  }
                  ... on Film {
                    filmCost
                  }
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(request, s_url, TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    private Task<Gateway> CreateGatewayAsync(Orders.OrderList orderList)
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b
                        .AddQueryType<Orders.Query>()
                        .AddMutationType<Orders.Mutation>()
                        .AddType<Orders.Book>()
                        .AddType<Orders.Film>(),
                    configureServices: services => services.AddSingleton(orderList))),
                ("shipping", CreateSourceSchema("shipping", b => b.AddQueryType<Shipping.Query>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    // orders lists o1, o2 and o3 in another order on every call. Order N has the item sN, the
    // replacement s(N + 3) and the measured item s(N + 6), and serves only the weights it provides.
    // The media of an order is the book sN with a provided weight, or the film s2 without one.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();
        }

        public sealed class Mutation
        {
            public List<Order> CreateOrders([Service] OrderList orderList) => orderList.GetNext();
        }

        public sealed class OrderList
        {
            private int _calls;

            public int Calls => _calls;

            public List<Order> GetNext()
                => (Interlocked.Increment(ref _calls) % 3) switch
                {
                    1 => [new(1), new(2), new(3)],
                    2 => [new(2), new(3), new(1)],
                    _ => [new(3), new(1), new(2)]
                };
        }

        public sealed record Order([property: GraphQLIgnore] int Number)
        {
            public string Id => $"o{Number}";

            [Provides("weight")]
            public Item GetItem() => new($"s{Number}", Number, null);

            [Provides("dimensions { weight }")]
            public Item GetMeasuredItem() => new($"s{Number + 6}", null, new Dimensions(Number + 6));

            public Item GetReplacement() => new($"s{Number + 3}", null, null);

            [Provides("... on Book { weight }")]
            public IMedia GetMedia() => Number == 2 ? new Film("s2") : new Book($"s{Number}", Number);
        }

        [InterfaceType("Media")]
        public interface IMedia
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Book(string Sku, [property: ExternalField] int? Weight) : IMedia;

        [EntityKey("sku")]
        public sealed record Film(string Sku) : IMedia;

        [EntityKey("sku")]
        public sealed record Item(
            string Sku,
            [property: ExternalField] int? Weight,
            [property: ExternalField] Dimensions? Dimensions);

        public sealed record Dimensions([property: ExternalField] int? Weight);
    }

    // inventory serves the weight N of everything, and the size 10 * N and the dimensions of the item sN.
    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Book? GetBookBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Film? GetFilmBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Book(string Sku)
        {
            public int? Weight => GetNumber(Sku);
        }

        [EntityKey("sku")]
        public sealed record Film(string Sku)
        {
            public int? Weight => GetNumber(Sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public int? Weight => GetNumber(Sku);

            public int? Size => 10 * GetNumber(Sku);

            public Dimensions? Dimensions => new(GetNumber(Sku));
        }

        public sealed record Dimensions(int? Weight);
    }

    // shipping computes the cost 10 * N + weight of everything, and the handling fee 100 * N + weight,
    // the packaging cost 1000 * N + weight and the label of the item sN.
    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Book? GetBookBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Film? GetFilmBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Book(string Sku)
        {
            public int? GetBookCost([Require("weight")] int? weight)
                => (10 * GetNumber(Sku)) + weight;
        }

        [EntityKey("sku")]
        public sealed record Film(string Sku)
        {
            public int? GetFilmCost([Require("weight")] int? weight)
                => (10 * GetNumber(Sku)) + weight;
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public string Name => $"name of {Sku}";

            public int? GetShippingCost([Require("weight")] int? weight)
                => (10 * GetNumber(Sku)) + weight;

            public int? GetHandlingFee([Require("weight")] int? weight)
                => (100 * GetNumber(Sku)) + weight;

            public int? GetPackagingCost([Require("dimensions.weight")] int? weight)
                => (1000 * GetNumber(Sku)) + weight;

            public string GetLabel([Require("weight")] int? weight, [Require("size")] int? size)
                => $"{Sku}, weight {weight}, size {size}";
        }
    }

    private static int GetNumber(string sku) => int.Parse(sku[1..]);
}
