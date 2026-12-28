using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class DeferSubscriptionTests : FusionTestBase
{
    private const string PlainTitleOperation = "subscription { onBookCreated { id title } }";

    private static readonly string[] s_titleEvents =
    [
        """{"onBookCreated":{"id":1,"title":"Title 1"}}""",
        """{"onBookCreated":{"id":2,"title":"Title 2"}}"""
    ];

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_FieldComesFromLookupSchema()
    {
        // arrange
        using var a = CreateSourceSchemaA();
        using var b = CreateSourceSchemaB();
        using var gateway = await CreateCompositeSchemaAsync([("A", a), ("B", b)]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("subscription { onBookCreated { id ... @defer { title } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        var events = new List<string>();
        await AssertAndMatchSnapshotAsync(gateway, request, result, results => CollectEvents(results, events));
        Assert.Equal(s_titleEvents, events);
        Assert.Equal(await ReadEventsAsync(client, new OperationRequest(PlainTitleOperation)), events);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_FieldComesFromSubscriptionSchema()
    {
        // arrange
        using var a = CreateSourceSchemaA();
        using var b = CreateSourceSchemaB();
        using var gateway = await CreateCompositeSchemaAsync([("A", a), ("B", b)]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("subscription { onBookCreated { id ... @defer { format } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        var events = new List<string>();
        await AssertAndMatchSnapshotAsync(gateway, request, result, results => CollectEvents(results, events));
        Assert.Equal(
            [
                """{"onBookCreated":{"id":1,"format":"Paper"}}""",
                """{"onBookCreated":{"id":2,"format":"Audio"}}"""
            ],
            events);
        Assert.Equal(
            await ReadEventsAsync(client, new OperationRequest("subscription { onBookCreated { id format } }")),
            events);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_DeferHasLabel()
    {
        // arrange
        using var a = CreateSourceSchemaA();
        using var b = CreateSourceSchemaB();
        using var gateway = await CreateCompositeSchemaAsync([("A", a), ("B", b)]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "subscription { onBookCreated { id ... @defer(label: \"a\") { title } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        var events = new List<string>();
        await AssertAndMatchSnapshotAsync(gateway, request, result, results => CollectEvents(results, events));
        Assert.Equal(s_titleEvents, events);
        Assert.Equal(await ReadEventsAsync(client, new OperationRequest(PlainTitleOperation)), events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Subscribe_Should_DeliverDeferredField_When_DeferIfIsVariable(bool flag)
    {
        // arrange
        using var a = CreateSourceSchemaA();
        using var b = CreateSourceSchemaB();
        using var gateway = await CreateCompositeSchemaAsync([("A", a), ("B", b)]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "subscription($flag: Boolean!) { onBookCreated { id ... @defer(if: $flag) { title } } }",
            variables: new Dictionary<string, object?> { ["flag"] = flag });

        // act
        using var result = await PostAsync(client, request);

        // assert
        var events = new List<string>();
        await AssertAndMatchSnapshotAsync(
            gateway,
            request,
            result,
            results => CollectEvents(results, events),
            postFix: flag ? "true" : "false");
        Assert.Equal(s_titleEvents, events);
        Assert.Equal(await ReadEventsAsync(client, new OperationRequest(PlainTitleOperation)), events);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredFields_When_DeferIsNested()
    {
        // arrange
        using var a = CreateSourceSchemaA();
        using var b = CreateSourceSchemaB();
        using var gateway = await CreateCompositeSchemaAsync([("A", a), ("B", b)]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "subscription { onBookCreated { id ... @defer { title ... @defer { format } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        var events = new List<string>();
        await AssertAndMatchSnapshotAsync(gateway, request, result, results => CollectEvents(results, events));
        Assert.Equal(
            [
                """{"onBookCreated":{"id":1,"title":"Title 1","format":"Paper"}}""",
                """{"onBookCreated":{"id":2,"title":"Title 2","format":"Audio"}}"""
            ],
            events);
        Assert.Equal(
            await ReadEventsAsync(client, new OperationRequest("subscription { onBookCreated { id title format } }")),
            events);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_DeferIsOnFragmentSpread()
    {
        // arrange
        using var a = CreateSourceSchemaA();
        using var b = CreateSourceSchemaB();
        using var gateway = await CreateCompositeSchemaAsync([("A", a), ("B", b)]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            subscription {
              onBookCreated {
                id
                ...BookTitle @defer
              }
            }

            fragment BookTitle on Book {
              title
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        var events = new List<string>();
        await AssertAndMatchSnapshotAsync(gateway, request, result, results => CollectEvents(results, events));
        Assert.Equal(s_titleEvents, events);
        Assert.Equal(await ReadEventsAsync(client, new OperationRequest(PlainTitleOperation)), events);
    }

    private TestServer CreateSourceSchemaA()
        => CreateSourceSchema(
            "A",
            b => b.AddQueryType<SourceA.Query>().AddSubscriptionType<SourceA.Subscription>());

    private TestServer CreateSourceSchemaB()
        => CreateSourceSchema("B", b => b.AddQueryType<SourceB.Query>());

    private static Task<GraphQLHttpResponse> PostAsync(GraphQLHttpClient client, OperationRequest request)
        => client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

    private static void CollectEvents(IReadOnlyList<OperationResult> results, List<string> events)
    {
        foreach (var result in results)
        {
            events.Add(result.Data.GetRawText());
        }
    }

    private static async Task<List<string>> ReadEventsAsync(GraphQLHttpClient client, OperationRequest request)
    {
        using var response = await PostAsync(client, request);
        var events = new List<string>();

        await foreach (var result in response.ReadAsResultStreamAsync()
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            using (result)
            {
                events.Add(result.Data.GetRawText());
            }
        }

        return events;
    }

    public static class SourceA
    {
        [EntityKey("id")]
        public record Book(int Id, string Format);

        public class Query
        {
            public string Foo() => "Foo";
        }

        public class Subscription
        {
            public async IAsyncEnumerable<Book> OnBookCreatedStream()
            {
                yield return new Book(1, "Paper");
                await Task.Delay(200);
                yield return new Book(2, "Audio");
            }

            [Subscribe(With = nameof(OnBookCreatedStream))]
            public Book OnBookCreated([EventMessage] Book book) => book;
        }
    }

    public static class SourceB
    {
        public record Book(int Id, string Title);

        public class Query
        {
            [Internal, Lookup]
            public Book? GetBookById(int id) => new(id, $"Title {id}");
        }
    }
}
