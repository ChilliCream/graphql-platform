using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Fusion.Diagnostics;
using HotChocolate.Fusion.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class SubscriptionStartTests : FusionTestBase
{
    private static readonly TimeSpan s_budget = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Subscribe_Should_ReturnRequestError_When_SubscribeResolverThrows()
    {
        // arrange
        using var server = CreateSourceSchema("A", ConfigureSourceSchema1);
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            includeOperationPlan: false);
        using var client = gateway.CreateClient();

        // act
        using var sse = await SubscriptionSseClient.StartAsync(
            client,
            "subscription { onRejected { id } }");
        var events = await sse.ReadToEndAsync();

        // assert
        events.MatchInlineSnapshots(
            [
                """
                event: next
                {
                  "errors": [
                    {
                      "message": "Subscribe rejected"
                    }
                  ]
                }
                """,
                """
                event: complete
                """
            ]);
    }

    [Fact]
    public async Task Subscribe_Should_ReturnGraphQLResponseJson_When_ClientAcceptsItAndSubscribeResolverThrows()
    {
        // arrange
        using var server = CreateSourceSchema("A", ConfigureSourceSchema1);
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            includeOperationPlan: false);
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:5000/graphql")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { query = "subscription { onRejected { id } }" }),
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/graphql-response+json"));

        // act
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        response.MatchInlineSnapshot(
            """
            Headers:
            Vary: Accept
            Content-Type: application/graphql-response+json; charset=utf-8
            Content-Length: 45
            -------------------------->
            Status Code: BadRequest
            -------------------------->
            {"errors":[{"message":"Subscribe rejected"}]}
            """);
    }

    [Fact]
    public async Task Subscribe_Should_SendErrorMessage_When_SubscribeResolverThrowsOverWebSocket()
    {
        // arrange
        using var server = CreateSourceSchema("A", ConfigureSourceSchema1);
        using var gateway = await CreateCompositeSchemaAsync([("A", server)]);
        using var socket = await SubscriptionWebSocketClient.ConnectAsync(
            gateway.CreateWebSocketClient());
        await socket.InitializeAsync();

        // act
        await socket.SendSubscribeAsync("1", "subscription { onRejected { id } }");
        var error = await socket.ReceiveAsync();
        await socket.SendAsync("""{"type":"ping"}""");
        var pong = await socket.ReceiveAsync();

        // assert
        new[] { error, pong }.MatchInlineSnapshots(
            [
                """
                {
                  "id": "1",
                  "type": "error",
                  "payload": [
                    {
                      "message": "Subscribe rejected"
                    }
                  ]
                }
                """,
                """
                {
                  "type": "pong"
                }
                """
            ]);
    }

    [Fact]
    public async Task Subscribe_Should_ReturnRequestError_When_SourceSchemaIsOffline()
    {
        // arrange
        using var server = CreateSourceSchema("A", ConfigureSourceSchema1, isOffline: true);
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            includeOperationPlan: false);
        using var client = gateway.CreateClient();

        // act
        using var sse = await SubscriptionSseClient.StartAsync(
            client,
            "subscription { onRejected { id } }");
        var events = await sse.ReadToEndAsync();

        // assert
        events.MatchInlineSnapshots(
            [
                """
                event: next
                {
                  "errors": [
                    {
                      "message": "Unexpected Execution Error"
                    }
                  ]
                }
                """,
                """
                event: complete
                """
            ]);
    }

    [Fact]
    public async Task Subscribe_Should_ReturnRequestError_When_StartTimesOut()
    {
        // arrange
        var pending = new PendingSubscribe();
        using var server = CreateSourceSchema(
            "A",
            ConfigureSourceSchema1,
            configureServices: services => services.AddSingleton(pending));
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            configureGatewayBuilder: builder =>
                builder.ModifyRequestOptions(
                    o => o.ExecutionTimeout = TimeSpan.FromMilliseconds(250)),
            includeOperationPlan: false);
        using var client = gateway.CreateClient();

        // a subscription to source schema A warms the path that the timed subscription takes
        using (var warmUp = await SubscriptionSseClient.StartAsync(
            client,
            "subscription { onBookCreated { id } }"))
        {
            await warmUp.ReadToEndAsync();
        }

        // act
        using var sse = await SubscriptionSseClient
            .StartAsync(client, "subscription { onPending { id } }")
            .WaitAsync(s_budget, TestContext.Current.CancellationToken);
        var events = await sse
            .ReadToEndAsync()
            .WaitAsync(s_budget, TestContext.Current.CancellationToken);

        // assert
        await pending.Started.Task.WaitAsync(s_budget, TestContext.Current.CancellationToken);
        events.MatchInlineSnapshots(
            [
                """
                event: next
                {
                  "errors": [
                    {
                      "message": "The request exceeded the configured timeout of 00:00:00.2500000.",
                      "extensions": {
                        "code": "HC0045"
                      }
                    }
                  ]
                }
                """,
                """
                event: complete
                """
            ]);
    }

    [Fact]
    public async Task Subscribe_Should_StreamEvents_When_StartSucceeds()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", ConfigureSourceSchema1);
        using var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<SourceSchema2.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("A", server1),
                ("B", server2)
            ],
            includeOperationPlan: false);
        using var client = gateway.CreateClient();

        // act
        using var sse = await SubscriptionSseClient.StartAsync(
            client,
            "subscription { onBookCreated { id title } }");
        var events = await sse.ReadToEndAsync();

        // assert
        events.MatchInlineSnapshots(
            [
                """
                event: next
                {
                  "data": {
                    "onBookCreated": {
                      "id": 1,
                      "title": "Foo"
                    }
                  }
                }
                """,
                """
                event: next
                {
                  "data": {
                    "onBookCreated": {
                      "id": 2,
                      "title": "Bar"
                    }
                  }
                }
                """,
                """
                event: next
                {
                  "data": {
                    "onBookCreated": {
                      "id": 3,
                      "title": "Baz"
                    }
                  }
                }
                """,
                """
                event: complete
                """
            ]);
    }

    [Fact]
    public async Task Subscribe_Should_EndStreamWithSubgraphErrors_When_RejectionArrivesInsideStream()
    {
        // arrange
        using var server = CreateSourceSchema(
            "A",
            ConfigureSourceSchema1,
            configureApplication: StreamRejections("A"));
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            includeOperationPlan: false);
        using var client = gateway.CreateClient();

        // act
        using var sse = await SubscriptionSseClient.StartAsync(
            client,
            "subscription { onDetailedRejection { id } }");
        var events = await sse
            .ReadToEndAsync()
            .WaitAsync(s_budget, TestContext.Current.CancellationToken);

        // assert
        var interaction = Assert.Single(Assert.Single(gateway.Interactions).Value.Values);
        Assert.Equal(HttpStatusCode.OK, interaction.StatusCode);
        Assert.Equal("text/event-stream; charset=utf-8", interaction.ContentType);
        interaction.Results.MatchInlineSnapshots(
            [
                """
                {
                  "errors": [
                    {
                      "message": "Subscribe rejected",
                      "extensions": {
                        "code": "REJECTED",
                        "detail": {
                          "a": 1,
                          "tags": [
                            "x"
                          ]
                        }
                      }
                    }
                  ]
                }
                """
            ]);
        events.MatchInlineSnapshots(
            [
                """
                event: next
                {
                  "errors": [
                    {
                      "message": "Subscribe rejected",
                      "extensions": {
                        "code": "REJECTED",
                        "detail": {
                          "a": 1,
                          "tags": [
                            "x"
                          ]
                        }
                      }
                    }
                  ]
                }
                """,
                """
                event: complete
                """
            ]);
    }

    [Fact]
    public async Task Subscribe_Should_SendErrorMessage_When_RejectionArrivesInsideStreamOverWebSocket()
    {
        // arrange
        using var server = CreateSourceSchema(
            "A",
            ConfigureSourceSchema1,
            configureApplication: StreamRejections("A"));
        using var gateway = await CreateCompositeSchemaAsync([("A", server)]);
        using var socket = await SubscriptionWebSocketClient.ConnectAsync(
            gateway.CreateWebSocketClient());
        await socket.InitializeAsync();

        // act
        await socket.SendSubscribeAsync("1", "subscription { onRejected { id } }");
        var error = await socket
            .ReceiveAsync()
            .WaitAsync(s_budget, TestContext.Current.CancellationToken);
        await socket.SendAsync("""{"type":"ping"}""");
        var pong = await socket
            .ReceiveAsync()
            .WaitAsync(s_budget, TestContext.Current.CancellationToken);

        // assert
        var interaction = Assert.Single(Assert.Single(gateway.Interactions).Value.Values);
        Assert.Equal(HttpStatusCode.OK, interaction.StatusCode);
        Assert.Equal("text/event-stream; charset=utf-8", interaction.ContentType);
        new[] { error, pong }.MatchInlineSnapshots(
            [
                """
                {
                  "id": "1",
                  "type": "error",
                  "payload": [
                    {
                      "message": "Subscribe rejected"
                    }
                  ]
                }
                """,
                """
                {
                  "type": "pong"
                }
                """
            ]);
    }

    [Fact]
    public async Task Subscribe_Should_KeepDataNull_When_EventHasDataNullAndErrors()
    {
        // arrange
        using var server = CreateSourceSchema("A", ConfigureSourceSchema1);
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            includeOperationPlan: false);
        using var client = gateway.CreateClient();

        // act
        using var sse = await SubscriptionSseClient.StartAsync(
            client,
            "subscription { onEventFails { id } }");
        var events = await sse
            .ReadToEndAsync()
            .WaitAsync(s_budget, TestContext.Current.CancellationToken);

        // assert
        events.MatchInlineSnapshots(
            [
                """
                event: next
                {
                  "errors": [
                    {
                      "message": "Event failed",
                      "path": [
                        "onEventFails"
                      ]
                    }
                  ],
                  "data": null
                }
                """,
                """
                event: complete
                """
            ]);
    }

    [Fact]
    public async Task Subscribe_Should_ReleaseSourceSchemaResponse_When_ClientAbortsDuringStart()
    {
        // arrange
        var pending = new PendingSubscribe();
        using var server = CreateSourceSchema(
            "A",
            b => ConfigureSourceSchema1(
                b.ModifyRequestOptions(o => o.ExecutionTimeout = TimeSpan.FromMinutes(5))),
            configureServices: services => services.AddSingleton(pending));
        var listener = new RecordingListener();
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            configureGatewayBuilder: builder => builder.AddDiagnosticEventListener(_ => listener));
        using var client = gateway.CreateClient();
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:5000/graphql")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { query = "subscription { onPending { id } }" }),
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        // releases the response, or observes the exception, that the aborted exchange ends with
        var exchange = client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, abort.Token)
            .ContinueWith(
                static task =>
                {
                    if (task.IsCompletedSuccessfully)
                    {
                        task.Result.Dispose();
                    }
                    else
                    {
                        _ = task.Exception;
                    }
                },
                TaskScheduler.Default);
        await pending.Started.Task.WaitAsync(s_budget, TestContext.Current.CancellationToken);

        // act
        await abort.CancelAsync();

        // assert
        await pending.Cancelled.Task.WaitAsync(s_budget, TestContext.Current.CancellationToken);
        await listener.RequestCompleted.Task.WaitAsync(
            s_budget,
            TestContext.Current.CancellationToken);
        await exchange.WaitAsync(s_budget, TestContext.Current.CancellationToken);
        var reported = Assert.Single(listener.Reported);
        Assert.Equal("RequestError: OperationCanceledException", reported);
    }

    private static Action<IApplicationBuilder> StreamRejections(string schemaName)
        => app =>
        {
            // A request that does not accept application/graphql-response+json gets its rejection
            // as an event of the stream instead of as a single result.
            app.Use(
                (context, next) =>
                {
                    var accept = context.Request.GetTypedHeaders().Accept
                        .Where(static value => !value.MediaType.Equals(
                            "application/graphql-response+json",
                            StringComparison.OrdinalIgnoreCase))
                        .Select(static value => value.ToString());
                    context.Request.Headers.Accept = string.Join(", ", accept);
                    return next(context);
                });
            app.UseWebSockets();
            app.UseRouting();
            app.UseEndpoints(endpoint => endpoint.MapGraphQL(schemaName: schemaName));
        };

    private static void ConfigureSourceSchema1(IRequestExecutorBuilder builder)
        => builder
            .AddQueryType<SourceSchema1.Query>()
            .AddSubscriptionType<SourceSchema1.Subscription>();

    private sealed class RecordingListener : FusionExecutionDiagnosticEventListener
    {
        public ConcurrentQueue<string> Reported { get; } = new();

        public TaskCompletionSource RequestCompleted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override IDisposable ExecuteRequest(RequestContext context)
            => new RequestScope(RequestCompleted);

        public override void RequestError(RequestContext context, Exception error)
            => Reported.Enqueue($"RequestError: {error.GetType().Name}");

        public override void RequestError(RequestContext context, IError error)
            => Reported.Enqueue($"RequestError: {error.Message}");

        public override void SourceSchemaTransportError(
            OperationPlanContext context,
            ExecutionNode node,
            string schemaName,
            Exception error)
            => Reported.Enqueue($"SourceSchemaTransportError: {error.GetType().Name}");

        public override void ExecutionNodeError(
            OperationPlanContext context,
            ExecutionNode node,
            Exception error)
            => Reported.Enqueue($"ExecutionNodeError: {error.GetType().Name}");

        public override void SubscriptionEventError(
            OperationPlanContext context,
            ExecutionNode node,
            string schemaName,
            ulong subscriptionId,
            Exception exception)
            => Reported.Enqueue($"SubscriptionEventError: {exception.GetType().Name}");

        private sealed class RequestScope(TaskCompletionSource completed) : IDisposable
        {
            public void Dispose() => completed.TrySetResult();
        }
    }

    public sealed class PendingSubscribe
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Cancelled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public static class SourceSchema1
    {
        [EntityKey("id")]
        public record Book(int Id);

        public class Query
        {
            public string Foo() => "Foo";
        }

        public class Subscription
        {
            public async IAsyncEnumerable<Book> OnBookCreatedStream()
            {
                yield return new Book(1);

                await Task.Delay(200);
                yield return new Book(2);

                await Task.Delay(200);
                yield return new Book(3);
            }

            [Subscribe(With = nameof(OnBookCreatedStream))]
            public Book OnBookCreated([EventMessage] Book book)
                => book;

            public IAsyncEnumerable<Book> OnRejectedStream()
                => throw new GraphQLException("Subscribe rejected");

            [Subscribe(With = nameof(OnRejectedStream))]
            public Book OnRejected([EventMessage] Book book)
                => book;

            public IAsyncEnumerable<Book> OnDetailedRejectionStream()
                => throw new GraphQLException(
                    ErrorBuilder.New()
                        .SetMessage("Subscribe rejected")
                        .SetCode("REJECTED")
                        .SetExtension(
                            "detail",
                            new Dictionary<string, object?>
                            {
                                ["a"] = 1,
                                ["tags"] = new[] { "x" }
                            })
                        .Build());

            [Subscribe(With = nameof(OnDetailedRejectionStream))]
            public Book OnDetailedRejection([EventMessage] Book book)
                => book;

            public async IAsyncEnumerable<Book> OnEventFailsStream()
            {
                await Task.CompletedTask;
                yield return new Book(1);
            }

            [Subscribe(With = nameof(OnEventFailsStream))]
            public Book OnEventFails([EventMessage] Book book)
                => throw new GraphQLException("Event failed");

            public async Task<IAsyncEnumerable<Book>> OnPendingStream(
                [Service] PendingSubscribe pending,
                CancellationToken cancellationToken)
            {
                await using var registration = cancellationToken.Register(
                    () => pending.Cancelled.TrySetResult());
                pending.Started.TrySetResult();

                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new UnreachableException();
            }

            [Subscribe(With = nameof(OnPendingStream))]
            public Book OnPending([EventMessage] Book book)
                => book;
        }
    }

    public static class SourceSchema2
    {
        public record Book(int Id, string Title);

        public class Query
        {
            [Internal, Lookup]
            public Book? GetBookById(int id)
                => id switch
                {
                    1 => new Book(1, "Foo"),
                    2 => new Book(2, "Bar"),
                    3 => new Book(3, "Baz"),
                    _ => null
                };
        }
    }
}
