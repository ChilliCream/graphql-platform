using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class InterfaceObjectTypeConditionTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ReturnFieldsOfEachItem_When_FragmentSelectsFieldsOfTwoInterfaceObjects()
    {
        // arrange
        var items = new Catalog.ItemList();
        using var gateway = await CreateGatewayAsync(items);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ... on Car {
                  rating
                  title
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
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, items.Calls);
    }

    [Fact]
    public async Task Execute_Should_ReturnFieldsOfEachItem_When_FragmentOfEachTypeSelectsFieldsOfTwoInterfaceObjects()
    {
        // arrange
        var items = new Catalog.ItemList();
        using var gateway = await CreateGatewayAsync(items);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                ... on Car {
                  title
                  rating
                }
                ... on Bike {
                  title
                  rating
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
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, items.Calls);
    }

    [Fact]
    public async Task Execute_Should_ReturnFieldsOfEachItem_When_TypeNameIsSelectedBesideTheFragment()
    {
        // arrange
        var items = new Catalog.ItemList();
        using var gateway = await CreateGatewayAsync(items);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              items {
                id
                __typename
                ... on Car {
                  title
                  rating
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
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, items.Calls);
    }

    private Task<Gateway> CreateGatewayAsync(Catalog.ItemList items)
        => CreateCompositeSchemaAsync(
            [
                (
                    "b",
                    CreateSourceSchema(
                        "b",
                        b => b.AddQueryType<Warehouse.Query>().AddType<Warehouse.Car>().AddType<Warehouse.Bike>())),
                (
                    "c",
                    CreateSourceSchema(
                        "c",
                        b => b
                            .AddQueryType<Catalog.Query>()
                            .AddObjectType<Catalog.Item>(d => d.Directive(InterfaceObject.Instance)),
                        services => services.AddSingleton(items))),
                (
                    "d",
                    CreateSourceSchema(
                        "d",
                        b => b
                            .AddQueryType<Ratings.Query>()
                            .AddObjectType<Ratings.Item>(d => d.Directive(InterfaceObject.Instance))))
            ],
            configureGatewayBuilder: builder => builder
                .ModifyPlannerOptions(options => options.MaxExpandedNodes = 2_000),
            enableGlobalObjectIdentification: false);

    // b defines the interface and its types. Item 2 is a bike, all other items are cars.
    public static class Warehouse
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public IItem GetItemById(string id) => id == "2" ? new Bike(id) : new Car(id);
        }

        [InterfaceType("Item")]
        [EntityKey("id")]
        public interface IItem
        {
            string Id { get; }

            string? Stock { get; }
        }

        [EntityKey("id")]
        public sealed record Car(string Id) : IItem
        {
            public string? Stock => $"Stock {Id}";
        }

        [EntityKey("id")]
        public sealed record Bike(string Id) : IItem
        {
            public string? Stock => $"Stock {Id}";
        }
    }

    // c lists the items 1, 2 and 3. Every call rotates the list by one, so that no order repeats
    // within one operation.
    public static class Catalog
    {
        public sealed class ItemList
        {
            private int _calls;

            public int Calls => _calls;

            public Item[] GetNext()
            {
                Item[] items = [new("1"), new("2"), new("3")];
                var offset = Interlocked.Increment(ref _calls) - 1;
                return [.. items.Skip(offset % items.Length), .. items.Take(offset % items.Length)];
            }
        }

        public sealed class Query
        {
            public Item[] GetItems([Service] ItemList items) => items.GetNext();

            [Lookup]
            [Internal]
            public Item GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string Title => $"Title {Id}";
        }
    }

    public static class Ratings
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string? Rating => $"Rating {Id}";
        }
    }
}
