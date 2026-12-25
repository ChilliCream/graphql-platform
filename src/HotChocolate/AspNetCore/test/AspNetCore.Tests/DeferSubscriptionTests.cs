using System.Net;
using System.Runtime.CompilerServices;
#if !NET11_0_OR_GREATER
using System.Net.Http.Json;
#endif
using HotChocolate.AspNetCore.Subscriptions.Protocols.GraphQLOverWebSocket;
using HotChocolate.AspNetCore.Tests.Utilities;
using HotChocolate.AspNetCore.Tests.Utilities.Subscriptions.GraphQLOverWebSocket;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.AspNetCore;

public sealed class DeferSubscriptionTests(TestServerFactory serverFactory)
    : SubscriptionTestBase(serverFactory)
{
    private const string DeferredSubscription = "subscription { onBookCreated { id ... @defer { title } } }";

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_TransportIsEventStream()
    {
        // arrange
        using var server = CreateBookServer();
        var client = server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/graphql");
        request.Content = JsonContent.Create(new { query = DeferredSubscription });
        request.Headers.Add("Accept", "text/event-stream");

        // act
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        content.MatchInlineSnapshot(
            """
            event: next
            data: {"data":{"onBookCreated":{"id":1,"title":"Title 1"}}}

            event: next
            data: {"data":{"onBookCreated":{"id":2,"title":"Title 2"}}}

            event: complete
            data:


            """);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_TransportIsGraphQLOverWebSocket()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        using var server = CreateBookServer();
        var client = CreateWebSocketClient(server);
        using var webSocket = await ConnectToServerAsync(client, ct);

        // act
        await webSocket.SendSubscribeAsync("abc", new SubscribePayload(DeferredSubscription), ct);
        var messages = new List<string?>();

        for (var i = 0; i < 2; i++)
        {
            using var message = await WaitForMessage(webSocket, Messages.Next, ct);
            messages.Add(message?.RootElement.GetRawText());
        }

        using var complete = await WaitForMessage(webSocket, Messages.Complete, ct);

        // assert
        Assert.NotNull(complete);
        messages.MatchInlineSnapshots(
        [
            """
            {"id":"abc","type":"next","payload":{"data":{"onBookCreated":{"id":1,"title":"Title 1"}}}}
            """,
            """
            {"id":"abc","type":"next","payload":{"data":{"onBookCreated":{"id":2,"title":"Title 2"}}}}
            """
        ]);
    }

    private TestServer CreateBookServer()
        => ServerFactory.Create(
            services => services
                .AddRouting()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .AddSubscriptionType<Subscription>()
                .ModifyOptions(o => o.EnableDefer = true),
            app => app
                .UseWebSockets()
                .UseRouting()
                .UseEndpoints(endpoints => endpoints.MapGraphQL()));

    public sealed class Query
    {
        public Book GetBook() => new(1);
    }

    public sealed class Subscription
    {
        [Subscribe(With = nameof(StreamBooks))]
        public Book OnBookCreated([EventMessage] Book book) => book;

        public async IAsyncEnumerable<Book> StreamBooks(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new Book(1);
            await Task.Delay(10, cancellationToken);
            yield return new Book(2);
        }
    }

    public sealed record Book(int Id)
    {
        public string GetTitle() => "Title " + Id;
    }
}
