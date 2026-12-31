using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.AspNetCore.Subscriptions.Protocols;
using HotChocolate.AspNetCore.Subscriptions.Protocols.GraphQLOverWebSocket;
using HotChocolate.AspNetCore.Tests.Utilities;
using HotChocolate.AspNetCore.Tests.Utilities.Subscriptions.GraphQLOverWebSocket;
using HotChocolate.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.PersistedOperations;
using HotChocolate.Text.Json;
using HotChocolate.Transport.Formatters;
using HotChocolate.Transport.Sockets.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using static System.Net.WebSockets.WebSocketCloseStatus;
using OperationRequest = HotChocolate.Transport.OperationRequest;

namespace HotChocolate.AspNetCore.Subscriptions.GraphQLOverWebSocket;

public sealed class WebSocketProtocolTests(
    TestServerFactory serverFactory,
    ITestOutputHelper output)
    : SubscriptionTestBase(serverFactory)
{
    [Fact]
    public Task Send_Connect_Accept()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                var message = await webSocket.ReceiveServerMessageAsync(ct);
                Assert.NotNull(message);
                Assert.Equal(Messages.ConnectionAccept, message.RootElement.GetProperty(MessageProperties.Type).GetString());
            });

    [Fact]
    public Task Send_Multiple_Connect_Messages_Close_Connection()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                await webSocket.SendConnectionInitAsync(ct);
                await WaitForMessage(webSocket, Messages.ConnectionAccept, ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue);
                Assert.Equal(CloseReasons.TooManyInitAttempts, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Send_Connect_Accept_Ping()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQL()
                        .ModifyServerOptions(o =>
                        {
                            o.Sockets.ConnectionInitializationTimeout =
                                TimeSpan.FromMilliseconds(1000);
                            o.Sockets.KeepAliveInterval = TimeSpan.FromMilliseconds(150);
                        }));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                await WaitForMessage(webSocket, Messages.ConnectionAccept, ct);
                var message = await WaitForMessage(
                    webSocket,
                    Messages.Ping,
                    TimeSpan.FromSeconds(5),
                    ct);
                Assert.NotNull(message);
                Assert.Equal(Messages.Ping, message.RootElement.GetProperty(MessageProperties.Type).GetString());
            });

    [Fact]
    public Task No_ConnectionInit_Timeout()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQL()
                        .ModifyServerOptions(o =>
                        {
                            o.Sockets.ConnectionInitializationTimeout =
                                TimeSpan.FromMilliseconds(50);
                            o.Sockets.KeepAliveInterval = TimeSpan.FromMilliseconds(150);
                        }));
                var client = CreateWebSocketClient(testServer);

                // act
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(
                    CloseReasons.ConnectionInitWaitTimeout,
                    (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Send_Connect_With_Auth_Accept()
        => RunTest(
            async ct =>
            {
                // arrange
                var interceptor = new AuthInterceptor();
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQLServer()
                        .AddSocketSessionInterceptor(_ => interceptor));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendConnectionInitAsync(new() { ["token"] = "abc " }, ct);

                // assert
                var message = await webSocket.ReceiveServerMessageAsync(ct);
                Assert.NotNull(message);
                Assert.Equal(Messages.ConnectionAccept, message.RootElement.GetProperty(MessageProperties.Type).GetString());
            });

    [Fact]
    public Task Send_Connect_With_Auth_Reject()
        => RunTest(
            async ct =>
            {
                // arrange
                var interceptor = new AuthInterceptor();
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQLServer()
                        .AddSocketSessionInterceptor(_ => interceptor));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.Forbidden, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Connection_Rejected_Should_Close_With_Forbidden()
        => RunTest(
            async ct =>
            {
                // arrange
                var interceptor = new RejectWithMessageInterceptor("You shall not pass.");
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQLServer()
                        .AddSocketSessionInterceptor(_ => interceptor));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.Forbidden, (int)webSocket.CloseStatus.Value);
                Assert.Equal("You shall not pass.", webSocket.CloseStatusDescription);
            });

    [Fact]
    public Task SendConnectionInitAsync_Should_CloseWith4401_When_InterceptorReturnsUnauthorized()
        => RunTest(
            async ct =>
            {
                // arrange
                var interceptor = new UnauthorizedWithMessageInterceptor("Sign in first.");
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQLServer()
                        .AddSocketSessionInterceptor(_ => interceptor));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                await webSocket.ReceiveServerMessageAsync(ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.Unauthorized, (int)webSocket.CloseStatus.Value);
                Assert.Equal("Sign in first.", webSocket.CloseStatusDescription);
            });

    [Fact]
    public Task Send_Connect_Accept_Explicit_Route()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateServer(b => b.MapGraphQLWebSocket());
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(
                    new("ws://localhost:5000/graphql/ws"),
                    ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                var message = await webSocket.ReceiveServerMessageAsync(ct);
                Assert.NotNull(message);
                Assert.Equal("connection_ack", message.RootElement.GetProperty("type").GetString());
            });

    [Fact]
    public Task Send_Connect_Accept_Explicit_Route_Explicit_Path()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateServer(b => b.MapGraphQLWebSocket("/foo/bar"));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(
                    new("ws://localhost:5000/foo/bar"),
                    ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                var message = await webSocket.ReceiveServerMessageAsync(ct);
                Assert.NotNull(message);
                Assert.Equal("connection_ack", message.RootElement.GetProperty("type").GetString());
            });

    [Fact]
    public Task Connect_With_Invalid_Protocol()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = testServer.CreateWebSocketClient();

                // act
                client.ConfigureRequest = r => r.Headers.SecWebSocketProtocol = "foo";
                using var socket = await client.ConnectAsync(SubscriptionUri, ct);

                // assert
                await WaitForServerClose(socket, ct);
                Assert.True(socket.CloseStatus.HasValue);
                Assert.Equal(ProtocolError, socket.CloseStatus.Value);
            });

    [Fact]
    public Task Subscribe_ReceiveDataOnMutation()
    {
        var snapshot = new Snapshot();

        return RunTest(
            async ct =>
            {
                // arrange
                var diagnostics = new SubscriptionTestDiagnostics();
                using var testServer = CreateStarWarsServer(
                    configureServices: c =>
                    {
                        c.AddGraphQL()
                            .AddDiagnosticEventListener(_ => diagnostics);
                    },
                    output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { stars } }");
                const string subscriptionId = "abc";

                // act
                await SendSubscribeAndWaitForRegistrationAsync(
                    webSocket,
                    subscriptionId,
                    payload,
                    diagnostics.WaitForSubscribedAsync,
                    ct);

                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query =
                            """
                            mutation {
                                createReview(episode: NEW_HOPE review: {
                                    commentary: "foo"
                                    stars: 5
                                }) {
                                    stars
                                }
                            }
                            """
                    });

                // assert
                var message = await WaitForMessage(webSocket, Messages.Next, ct);
                Assert.NotNull(message);
                await snapshot.Add(message).MatchAsync(ct);
            });
    }

    [Fact]
    public Task Subscribe_With_PersistedQuery_Extension_Only_Works()
        => RunTest(
            async ct =>
            {
                // arrange
                var storage = new OperationStorage();
                var hashProvider = new MD5DocumentHashProvider(HashFormat.Base64);
                var diagnostics = new SubscriptionTestDiagnostics();
                const string query = "subscription { onReview(episode: NEW_HOPE) { stars } }";
                var hash = hashProvider.ComputeHash(Encoding.UTF8.GetBytes(query)).Value;
                storage.AddOperation(hash, query);

                using var testServer = CreateStarWarsServer(
                    configureServices: services => services
                        .AddGraphQLServer()
                        .AddMD5DocumentHashProvider(HashFormat.Base64)
                        .AddDiagnosticEventListener(_ => diagnostics)
                        .ConfigureSchemaServices(c => c.AddSingleton<IOperationDocumentStorage>(storage)),
                    output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var subscribeMessage = JsonSerializer.Serialize(
                    new
                    {
                        type = "subscribe",
                        id = "abc",
                        payload = new
                        {
                            extensions = new Dictionary<string, object?>
                            {
                                ["persistedQuery"] = new Dictionary<string, object?>
                                {
                                    ["version"] = 1,
                                    [hashProvider.Name] = hash
                                }
                            }
                        }
                    });

                // act
                await webSocket.SendMessageAsync(subscribeMessage, ct);
                await diagnostics.WaitForSubscribedAsync(ct);

                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query =
                            """
                            mutation {
                                createReview(episode: NEW_HOPE review: {
                                    commentary: "foo"
                                    stars: 5
                                }) {
                                    stars
                                }
                            }
                            """
                    });

                // assert
                var message = await WaitForMessage(webSocket, Messages.Next, ct);
                Assert.NotNull(message);
            });

    [Fact]
    public Task Subscribe_Id_Not_Unique()
    {
        return RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { stars } }");
                const string subscriptionId = "abc";

                // act
                await webSocket.SendSubscribeAsync(subscriptionId, payload, ct);
                await webSocket.SendSubscribeAsync(subscriptionId, payload, ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue);
                Assert.Equal(CloseReasons.SubscriberNotUnique, (int)webSocket.CloseStatus.Value);
            });
    }

    [Fact]
    public Task Send_Subscribe_No_Auth_Close()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { stars } }");
                const string subscriptionId = "abc";
                await webSocket.SendSubscribeAsync(subscriptionId, payload, ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue);
                Assert.Equal(CloseReasons.Unauthorized, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Send_Subscribe_No_Id()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                // act

                await webSocket.SendMessageAsync("{ \"type\": \"subscribe\" }", ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue);
                Assert.Equal(CloseReasons.ProtocolError, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Send_Subscribe_Empty_Id()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                // act

                await webSocket.SendMessageAsync("{ \"type\": \"subscribe\", \"id\": \"\" }", ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue);
                Assert.Equal(CloseReasons.ProtocolError, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public async Task Send_Subscribe_Complete()
    {
        await RunTest(
            async ct =>
            {
                // arrange
                var diagnostics = new SubscriptionTestDiagnostics();
                using var testServer = CreateStarWarsServer(
                    configureServices: services
                        => services
                            .AddGraphQL()
                            .AddDiagnosticEventListener(_ => diagnostics),
                    output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { stars } }");
                const string subscriptionId = "abc";
                await SendSubscribeAndWaitForRegistrationAsync(
                    webSocket,
                    subscriptionId,
                    payload,
                    diagnostics.WaitForSubscribedAsync,
                    ct);

                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query =
                            """
                            mutation {
                                createReview(
                                    episode: NEW_HOPE
                                    review: { commentary: "foo", stars: 5 }
                                ) {
                                    stars
                                }
                            }
                            """
                    });

                await WaitForMessage(webSocket, Messages.Next, ct);

                // act
                await webSocket.SendCompleteAsync(subscriptionId, ct);
                await diagnostics.WaitForUnsubscribeAsync(ct);

                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query =
                            """
                            mutation {
                                createReview(
                                    episode: NEW_HOPE
                                    review: { commentary: "foo", stars: 5 }
                                ) {
                                    stars
                                }
                            }
                            """
                    });

                // assert
                Assert.True(await AssertNoMessage(webSocket, Messages.Next, ct));
                await diagnostics.WaitForCloseAsync(ct);
            });
    }

    [Fact]
    public async Task Send_Subscribe_Complete_From_Server()
    {
        await RunTest(
            async ct =>
            {
                // arrange
                var diagnostics = new SubscriptionTestDiagnostics();
                using var testServer = CreateStarWarsServer(
                    configureServices: services
                        => services
                            .AddGraphQL()
                            .AddDiagnosticEventListener(_ => diagnostics),
                    output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { stars } }");
                const string subscriptionId = "abc";
                await SendSubscribeAndWaitForRegistrationAsync(
                    webSocket,
                    subscriptionId,
                    payload,
                    diagnostics.WaitForSubscribedAsync,
                    ct);

                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query =
                            """
                            mutation {
                                createReview(
                                    episode: NEW_HOPE
                                    review: { commentary: "foo", stars: 5 }
                                ) {
                                    stars
                                }
                            }
                            """
                    });

                await WaitForMessage(webSocket, Messages.Next, ct);

                // act
                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query =
                            """
                            mutation {
                                complete(episode:NEW_HOPE)
                            }
                            """
                    });

                // assert
                await WaitForMessage(webSocket, Messages.Complete, ct);
                await diagnostics.WaitForUnsubscribeAsync(ct);
                await diagnostics.WaitForCloseAsync(ct);
            });
    }

    [Fact]
    public async Task Send_Subscribe_100x_Complete_From_Server()
    {
        await RunTest(
            async ct =>
            {
                // arrange
                var diagnostics = new SubscriptionTestDiagnostics();
                using var testServer = CreateStarWarsServer(
                    configureServices: services
                        => services
                            .AddGraphQL()
                            .AddDiagnosticEventListener(_ => diagnostics),
                    output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { stars } }");

                var stopwatch = Stopwatch.StartNew();

                for (var i = 0; i < 100; i++)
                {
                    await webSocket.SendSubscribeAsync(i.ToString(), payload, ct);
                }

                await diagnostics.WaitForSubscribedAsync(100, ct);

                output.WriteLine($"Subscribed in {stopwatch.ElapsedMilliseconds}ms");

                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query =
                            """
                            mutation {
                                createReview(
                                    episode: NEW_HOPE
                                    review: { commentary: "foo", stars: 5 }
                                ) {
                                    stars
                                }
                            }
                            """
                    });

                for (var i = 0; i < 100; i++)
                {
                    await WaitForMessage(webSocket, Messages.Next, ct);
                }

                // act
                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query = "mutation { complete(episode:NEW_HOPE) }"
                    });

                // assert
                for (var i = 0; i < 100; i++)
                {
                    await WaitForMessage(webSocket, Messages.Complete, ct);
                }

                await diagnostics.WaitForUnsubscribeAsync(ct);
                await diagnostics.WaitForCloseAsync(ct);
            });
    }

    [Fact]
    public Task Send_Subscribe_SyntaxError()
    {
        var snapshot = new Snapshot();

        return RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { 123 } }");
                const string subscriptionId = "abc";

                // act
                await webSocket.SendSubscribeAsync(subscriptionId, payload, ct);

                // assert
                var message = await WaitForMessage(webSocket, Messages.Error, ct);
                Assert.NotNull(message);
                await snapshot.Add(message).MatchAsync(ct);
            });
    }

    [Fact]
    public Task Send_Subscribe_ValidationError()
    {
        var snapshot = new Snapshot();

        return RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { _stars } }");
                const string subscriptionId = "abc";

                // act
                await webSocket.SendSubscribeAsync(subscriptionId, payload, ct);

                // assert
                var message = await WaitForMessage(webSocket, Messages.Error, ct);
                Assert.NotNull(message);
                await snapshot.Add(message).MatchAsync(ct);
            });
    }

    [Fact]
    public Task Subscribe_With_Error_Should_Not_Send_Complete_After_Error()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { _stars } }");
                const string subscriptionId = "abc";

                // act
                await webSocket.SendSubscribeAsync(subscriptionId, payload, ct);

                // assert
                // the error message terminates the operation, so no complete may follow for the id.
                var error = await WaitForMessage(webSocket, Messages.Error, ct);
                Assert.NotNull(error);
                Assert.Equal(
                    subscriptionId,
                    error.RootElement.GetProperty(MessageProperties.Id).GetString());
                Assert.True(
                    await AssertNoMessage(webSocket, Messages.Complete, ct),
                    "No complete message may be sent after an error.");
            });

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(401)]
    public Task SendSubscribeAsync_Should_CloseWith4401_When_ResponseStreamEndsRequestingUnauthorized(
        object requestedStatusCode)
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQL()
                        .UseRequest(_ => context =>
                        {
                            ResponseStream? stream = null;
                            stream = new ResponseStream(
                                () => ReadUnauthorizedEndingEventsAsync(stream!, requestedStatusCode));
                            context.Result = stream;
                            return ValueTask.CompletedTask;
                        }));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload("subscription { onReview(episode: NEW_HOPE) { stars } }");
                const string subscriptionId = "abc";

                // act
                await webSocket.SendSubscribeAsync(subscriptionId, payload, ct);

                // assert
                var message = await WaitForMessage(webSocket, Messages.Next, ct);
                Assert.NotNull(message);
                Assert.Equal(
                    """{"id":"abc","type":"next","payload":{"extensions":{"event":1}}}""",
                    message.RootElement.GetRawText());
                await webSocket.ReceiveServerMessageAsync(ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.Unauthorized, (int)webSocket.CloseStatus.Value);
                Assert.Equal("Unauthorized", webSocket.CloseStatusDescription);
            });

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public Task SendSubscribeAsync_Should_SendErrorAndStop_When_ResponseStreamYieldsAnErrorResultWithAStatusCode(
        HttpStatusCode requestedStatusCode)
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQL()
                        .UseRequest(_ => context =>
                        {
                            context.Result = new ResponseStream(() => ReadFaultEndingEventsAsync(requestedStatusCode));
                            return ValueTask.CompletedTask;
                        }));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload("subscription { onReview(episode: NEW_HOPE) { stars } }");
                const string subscriptionId = "abc";

                // act
                await webSocket.SendSubscribeAsync(subscriptionId, payload, ct);

                // assert
                var next = await WaitForMessage(webSocket, Messages.Next, ct);
                var error = await WaitForMessage(webSocket, Messages.Error, ct);
                await webSocket.SendPingAsync(ct);
                var afterError = await WaitForMessage(webSocket, _ => true, TimeSpan.FromSeconds(1), ct);
                Assert.Equal(
                    """{"id":"abc","type":"next","payload":{"extensions":{"event":1}}}""",
                    next?.RootElement.GetRawText());
                Assert.Equal(
                    """{"id":"abc","type":"error","payload":[{"message":"Unexpected Execution Error"}]}""",
                    error?.RootElement.GetRawText());
                Assert.Equal(Messages.Pong, afterError?.RootElement.GetProperty(MessageProperties.Type).GetString());
                Assert.False(webSocket.CloseStatus.HasValue, "Connection is open.");
            });

    [Fact]
    public Task Subscribe_Should_Send_Error_When_Request_Is_Variable_Batch()
    {
        var snapshot = new Snapshot();

        return RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                const string subscribeMessage =
                    """
                    {
                      "id": "abc",
                      "type": "subscribe",
                      "payload": {
                        "query": "query($episode: Episode) { hero(episode: $episode) { name } }",
                        "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
                      }
                    }
                    """;

                // act
                await webSocket.SendMessageAsync(subscribeMessage, ct);

                // assert
                var message = await WaitForMessage(webSocket, Messages.Error, ct);
                Assert.NotNull(message);
                snapshot.Add(message).MatchInline(
                    """
                    {
                      "id": "abc",
                      "type": "error",
                      "payload": [
                        {
                          "message": "Variable batching is not supported for WebSocket requests.",
                          "extensions": {
                            "code": "HC0009"
                          }
                        }
                      ]
                    }
                    """);
            });
    }

    [Fact]
    public Task Subscribe_Should_Send_Error_When_Request_Batch_Contains_Variable_Batch()
    {
        var snapshot = new Snapshot();

        return RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                const string subscribeMessage =
                    """
                    {
                      "id": "abc",
                      "type": "subscribe",
                      "payload": [
                        { "query": "{ hero { name } }" },
                        {
                          "query": "query($episode: Episode) { hero(episode: $episode) { name } }",
                          "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
                        }
                      ]
                    }
                    """;

                // act
                await webSocket.SendMessageAsync(subscribeMessage, ct);

                // assert
                var message = await WaitForMessage(webSocket, Messages.Error, ct);
                Assert.NotNull(message);
                snapshot.Add(message).MatchInline(
                    """
                    {
                      "id": "abc",
                      "type": "error",
                      "payload": [
                        {
                          "message": "Variable batching is not supported for WebSocket requests.",
                          "extensions": {
                            "code": "HC0009"
                          }
                        }
                      ]
                    }
                    """);
            });
    }

    [Fact]
    public Task Connection_Init_Received_In_Time_Should_Not_Timeout_When_OnConnect_Is_Slow()
        => RunTest(
            async ct =>
            {
                // arrange
                // the init timeout is shorter than the OnConnect delay, so a spurious 4408 would
                // fire if receipt of the init message was not tracked separately from acceptance.
                var interceptor = new SlowConnectInterceptor(TimeSpan.FromMilliseconds(500));
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQL()
                        .AddSocketSessionInterceptor(_ => interceptor)
                        .ModifyServerOptions(o =>
                        {
                            o.Sockets.ConnectionInitializationTimeout =
                                TimeSpan.FromMilliseconds(100);
                        }));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendConnectionInitAsync(ct);

                // assert
                var message = await WaitForMessage(
                    webSocket,
                    Messages.ConnectionAccept,
                    TimeSpan.FromSeconds(5),
                    ct);
                Assert.NotNull(message);
                Assert.Equal(
                    Messages.ConnectionAccept,
                    message.RootElement.GetProperty(MessageProperties.Type).GetString());
                Assert.False(webSocket.CloseStatus.HasValue, "Connection should not be closed.");
            });

    [Fact]
    public Task Send_Ping()
    {
        var snapshot = new Snapshot();

        return RunTest(
            async ct =>
            {
                // arrange
                var interceptor = new PingPongInterceptor();
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQLServer()
                        .AddSocketSessionInterceptor(_ => interceptor));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                // act
                await webSocket.SendPingAsync(ct);

                // assert
                var message = await WaitForMessage(webSocket, Messages.Pong, ct);
                Assert.NotNull(message);
                await snapshot.Add(message).MatchAsync(ct);
            });
    }

    [Fact]
    public Task Send_Ping_With_Payload()
    {
        var snapshot = new Snapshot();

        return RunTest(
            async ct =>
            {
                // arrange
                var interceptor = new PingPongInterceptor();
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQLServer()
                        .AddSocketSessionInterceptor(_ => interceptor));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                // act
                await webSocket.SendPingAsync(
                    new Dictionary<string, object?> { ["abc"] = "def" },
                    ct);

                // assert
                var message = await WaitForMessage(webSocket, Messages.Pong, ct);
                Assert.NotNull(message);
                await snapshot.Add(message).MatchAsync(ct);
            });
    }

    [Fact]
    public Task Send_Pong()
        => RunTest(
            async ct =>
            {
                // arrange
                var interceptor = new PingPongInterceptor();
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQLServer()
                        .AddSocketSessionInterceptor(_ => interceptor));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                // act
                await webSocket.SendPongAsync(ct);

                // assert
                await WaitForConditions(() => interceptor.OnPongInvoked, ct);
                Assert.Null(interceptor.Payload);
            });

    [Fact]
    public Task Send_Pong_With_Payload()
    {
        var snapshot = new Snapshot();

        return RunTest(
            async ct =>
            {
                // arrange
                snapshot.Clear();
                var interceptor = new PingPongInterceptor();
                using var testServer = CreateStarWarsServer(
                    configureServices: s => s
                        .AddGraphQLServer()
                        .AddSocketSessionInterceptor(_ => interceptor));
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                // act
                await webSocket.SendPongAsync(
                    new Dictionary<string, object?> { ["abc"] = "def" },
                    ct);

                // assert
                await WaitForConditions(() => interceptor.OnPongInvoked, ct);
                await snapshot.Add(interceptor.Payload).MatchAsync(ct);
            });
    }

    [Fact]
    public Task Send_Invalid_Message_String()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendMessageAsync("hello", ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.ProtocolError, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Malformed_Message_Should_Close_With_BadRequest()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendMessageAsync("{ \"type\": \"connection_init\"", ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.ProtocolError, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Send_Invalid_Message_No_Type()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendMessageAsync("{ }", ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.ProtocolError, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Send_Invalid_Message_Invalid_Type()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                // act
                await webSocket.SendMessageAsync("{ \"type\": \"abc\" }", ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.ProtocolError, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Send_Invalid_Message_Not_An_Object()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await client.ConnectAsync(SubscriptionUri, ct);

                // act
                await webSocket.SendMessageAsync("[]", ct);

                // assert
                await WaitForServerClose(webSocket, ct);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(CloseReasons.ProtocolError, (int)webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Client_Close_Should_Receive_Server_Close_Frame()
        => RunTest(
            async ct =>
            {
                // arrange
                using var testServer = CreateStarWarsServer(output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                // act
                // the client initiates a clean close and awaits the server's answering
                // close frame (RFC 6455 5.5.1). Without the answering frame this would
                // fault with an IOException and degrade to an abnormal closure (1006).
                await webSocket.CloseAsync(NormalClosure, "I want to close.", ct);

                // assert
                Assert.Equal(WebSocketState.Closed, webSocket.State);
                Assert.True(webSocket.CloseStatus.HasValue, "Connection is closed.");
                Assert.Equal(NormalClosure, webSocket.CloseStatus.Value);
            });

    [Fact]
    public Task Subscribe_Cancel()
    {
        return RunTest(
            async ct =>
            {
                // arrange
                var diagnostics = new SubscriptionTestDiagnostics();
                var subscriptionRequest = new OperationRequest(
                    "subscription { onReview(episode: NEW_HOPE) { stars } }");

                using var testServer = CreateStarWarsServer(
                    configureServices: services => services
                        .AddGraphQL()
                        .AddDiagnosticEventListener(_ => diagnostics),
                    output: output);
                var webSocketClient = CreateWebSocketClient(testServer);
                using var webSocket = await webSocketClient.ConnectAsync(SubscriptionUri, ct);

                var client = await SocketClient.ConnectAsync(webSocket, ct);

                // act
                var socketResult = await client.ExecuteAsync(subscriptionRequest, ct);
                await diagnostics.WaitForSubscribedAsync(ct);

                socketResult.Dispose();
                await diagnostics.WaitForUnsubscribeAsync(ct);

                socketResult = await client.ExecuteAsync(subscriptionRequest, ct);
                await diagnostics.WaitForSubscribedAsync(2, ct);

                socketResult.Dispose();
                await diagnostics.WaitForUnsubscribeAsync(2, ct);
            });
    }

    [Fact]
    public Task Subscribe_ReceiveDataOnMutation_StripNull()
        => RunTest(
            async ct =>
            {
                // arrange
                var diagnostics = new SubscriptionTestDiagnostics();
                using var testServer = CreateStarWarsServer(
                    configureServices: c =>
                        c.AddGraphQL()
                            .AddDiagnosticEventListener(_ => diagnostics)
                            .AddWebSocketPayloadFormatter(
                                _ => new DefaultWebSocketPayloadFormatter(
                                    new WebSocketPayloadFormatterOptions
                                    {
                                        Json = new JsonResultFormatterOptions
                                        {
                                            NullIgnoreCondition = JsonNullIgnoreCondition.FieldsAndLists
                                        }
                                    })),
                    output: output);
                var client = CreateWebSocketClient(testServer);
                using var webSocket = await ConnectToServerAsync(client, ct);

                var payload = new SubscribePayload(
                    "subscription { onReview(episode: NEW_HOPE) { stars, commentary } }");
                const string subscriptionId = "abc";

                // act
                await SendSubscribeAndWaitForRegistrationAsync(
                    webSocket,
                    subscriptionId,
                    payload,
                    diagnostics.WaitForSubscribedAsync,
                    ct);

                await testServer.SendPostRequestAsync(
                    new ClientQueryRequest
                    {
                        Query =
                            """
                            mutation {
                                createReview(episode: NEW_HOPE review: {
                                    stars: 5
                                    commentary: null
                                }) {
                                    stars
                                    commentary
                                }
                            }
                            """
                    });

                // assert
                var message = await WaitForMessage(webSocket, Messages.Next, ct);
                Assert.NotNull(message);
                var messagePayload = message.RootElement.GetProperty("payload");
                var messageData = messagePayload.GetProperty("data");
                var messageOnReview = messageData.GetProperty("onReview");
                Assert.False(messageOnReview.TryGetProperty("commentary", out _));
            });

    private sealed class OperationStorage : IOperationDocumentStorage
    {
        private readonly Dictionary<string, OperationDocument> _cache =
            [with(StringComparer.Ordinal)];

        public ValueTask<IOperationDocument?> TryReadAsync(
            OperationDocumentId documentId,
            CancellationToken cancellationToken = default)
            => _cache.TryGetValue(documentId.Value, out var value)
                ? new ValueTask<IOperationDocument?>(value)
                : new ValueTask<IOperationDocument?>(default(IOperationDocument));

        public ValueTask SaveAsync(
            OperationDocumentId documentId,
            IOperationDocument document,
            CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public void AddOperation(string key, string sourceText)
        {
            var doc = new OperationDocument(Utf8GraphQLParser.Parse(sourceText));
            _cache.Add(key, doc);
        }
    }

    private sealed class AuthInterceptor : DefaultSocketSessionInterceptor
    {
        public override ValueTask<ConnectionStatus> OnConnectAsync(
            ISocketSession session,
            IOperationMessagePayload connectionInitMessage,
            CancellationToken cancellationToken = default)
        {
            var payload = connectionInitMessage.Payload?.Deserialize<Auth>();

            if (payload?.Token is not null)
            {
                return base.OnConnectAsync(session, connectionInitMessage, cancellationToken);
            }

            return new(ConnectionStatus.Reject());
        }

        private sealed class Auth
        {
            [JsonPropertyName("token")]
            public string? Token { get; init; }
        }
    }

    private sealed class RejectWithMessageInterceptor(string message)
        : DefaultSocketSessionInterceptor
    {
        public override ValueTask<ConnectionStatus> OnConnectAsync(
            ISocketSession session,
            IOperationMessagePayload connectionInitMessage,
            CancellationToken cancellationToken = default)
            => new(ConnectionStatus.Reject(message));
    }

    private static async IAsyncEnumerable<OperationResult> ReadUnauthorizedEndingEventsAsync(
        ResponseStream stream,
        object statusCode)
    {
        yield return new OperationResult(
            ImmutableOrderedDictionary<string, object?>.Empty.Add("event", 1));

        stream.ContextData = stream.ContextData.SetItem(
            ExecutionContextData.HttpStatusCode,
            statusCode);

        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<OperationResult> ReadFaultEndingEventsAsync(
        HttpStatusCode requestedStatusCode)
    {
        yield return new OperationResult(
            ImmutableOrderedDictionary<string, object?>.Empty.Add("event", 1));

        var fault = OperationResult.FromError(
            ErrorBuilder.New().SetMessage("Unexpected Execution Error").Build());
        fault.ContextData = fault.ContextData.Add(
            ExecutionContextData.HttpStatusCode,
            requestedStatusCode);

        await Task.CompletedTask;

        yield return fault;

        yield return new OperationResult(
            ImmutableOrderedDictionary<string, object?>.Empty.Add("event", 2));
    }

    private sealed class UnauthorizedWithMessageInterceptor(string message)
        : DefaultSocketSessionInterceptor
    {
        public override ValueTask<ConnectionStatus> OnConnectAsync(
            ISocketSession session,
            IOperationMessagePayload connectionInitMessage,
            CancellationToken cancellationToken = default)
            => new(ConnectionStatus.Unauthorized(message));
    }

    private sealed class SlowConnectInterceptor(TimeSpan delay)
        : DefaultSocketSessionInterceptor
    {
        public override async ValueTask<ConnectionStatus> OnConnectAsync(
            ISocketSession session,
            IOperationMessagePayload connectionInitMessage,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(delay, cancellationToken);
            return await base.OnConnectAsync(session, connectionInitMessage, cancellationToken);
        }
    }

    private sealed class PingPongInterceptor : DefaultSocketSessionInterceptor
    {
        public bool OnPongInvoked { get; private set; }

        public Dictionary<string, string?>? Payload { get; private set; }

        public override ValueTask<IReadOnlyDictionary<string, object?>?> OnPingAsync(
            ISocketSession session,
            IOperationMessagePayload pingMessage,
            CancellationToken cancellationToken = default)
        {
            var payload = pingMessage.Payload?.Deserialize<Dictionary<string, string?>>();
            var responsePayload = new Dictionary<string, object?> { ["touched"] = true };

            if (payload is not null)
            {
                foreach (var (key, value) in payload)
                {
                    responsePayload[key] = value;
                }
            }

            return new(responsePayload);
        }

        public override ValueTask OnPongAsync(
            ISocketSession session,
            IOperationMessagePayload pongMessage,
            CancellationToken cancellationToken = default)
        {
            OnPongInvoked = true;
            Payload = pongMessage.Payload?.Deserialize<Dictionary<string, string?>>();
            return base.OnPongAsync(session, pongMessage, cancellationToken);
        }
    }
}
