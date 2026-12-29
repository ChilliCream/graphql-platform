using System.Net;
using System.Text;
using System.Text.Json;
using HotChocolate.AspNetCore.Tests.Utilities;
using HotChocolate.Language;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static HotChocolate.AspNetCore.Tests.Utilities.TestServerExtensions;

namespace HotChocolate.Transport.Http.Tests;

public sealed class GraphQLHttpClientTests : ServerTestBase
{
    /// <inheritdoc />
    public GraphQLHttpClientTests(TestServerFactory serverFactory) : base(serverFactory) { }

    [Fact]
    public async Task Post_Http_200_Wrong_Content_Type()
    {
        // arrange
        var httpClient = new HttpClient(new CustomHttpClientHandler(HttpStatusCode.OK));

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        var response = await client.PostAsync(
            query,
            "http://localhost:5000/graphql",
            TestContext.Current.CancellationToken);

        async Task Error() => await response.ReadAsResultAsync();

        // assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(Error);
        Assert.Equal("Received a successful response with an unexpected content type.", exception.Message);
    }

    [Fact]
    public async Task Post_Http_404_Wrong_Content_Type()
    {
        var httpClient = new HttpClient(new CustomHttpClientHandler(HttpStatusCode.NotFound));

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        var response = await client.PostAsync(
            query,
            "http://localhost:5000/graphql",
            TestContext.Current.CancellationToken);

        async Task Error() => await response.ReadAsResultAsync();

        // assert
        await Assert.ThrowsAsync<HttpRequestException>(Error);
    }

    [Fact]
    public async Task Post_Transport_Error()
    {
        var httpClient = new HttpClient(new CustomHttpClientHandler());

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        async Task Error() => await client.PostAsync(query, "http://localhost:5000/graphql");

        // assert
        var exception = await Assert.ThrowsAsync<Exception>(Error);
        Assert.Equal("Something went wrong", exception.Message);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_RequestUri()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.PostAsync(query, new Uri(CreateUrl("/graphql")), cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_RequestUriString()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.PostAsync(query, CreateUrl("/graphql"), cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_BaseAddress()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.PostAsync(query, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_Variables_With_RequestUri()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };

        var requestUri = new Uri(CreateUrl("/graphql"));

        // act
        var response = await client.PostAsync(query, variables, requestUri, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_Variables_With_RequestUriString()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };

        var requestUri = CreateUrl("/graphql");

        // act
        var response = await client.PostAsync(query, variables, requestUri, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_JsonElement_Variable()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($traits: Any!) {
              heroByTraits(traits: $traits) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?>
        {
            ["traits"] = JsonSerializer.SerializeToElement(new { lastJedi = true })
        };

        var requestUri = CreateUrl("/graphql");

        // act
        var response = await client.PostAsync(query, variables, requestUri, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "heroByTraits": {
                  "name": "Luke Skywalker"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_Variables_With_BaseAddress()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };

        // act
        var response = await client.PostAsync(query, variables, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_OperationName()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        var operation = new OperationRequest(
            """
            query A($episode: Episode!) {
              hero(episode: $episode) {
                A: name
              }
            }

            query B($episode: Episode!) {
              hero(episode: $episode) {
                B: name
              }
            }
            """,
            operationName: "B",
            variables: new Dictionary<string, object?> { ["episode"] = "JEDI" });

        var requestUri = new Uri(CreateUrl("/graphql"));

        // act
        var response = await client.PostAsync(operation, requestUri, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "B": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Post_GraphQL_Query_With_OnError()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = ServerFactory.Create(
            services => services
                .AddRouting()
                .AddGraphQLServer()
                .UseRequest(next => async context =>
                {
                    context.ContextData["mode"] = context.Request.ErrorHandlingMode;

                    await next(context);
                })
                .UseDefaultPipeline()
                .AddQueryType(desc =>
                {
                    desc.Name("Query");

                    desc.Field("errorHandlingMode")
                        .Resolve(ctx => (ErrorHandlingMode?)ctx.ContextData["mode"]);
                }),
            app => app
                .UseRouting()
                .UseEndpoints(e => e.MapGraphQL()));
        var httpClient = server.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query {
              errorHandlingMode
            }
            """;

        // act
        var response = await client.PostAsync(
            new OperationRequest(query, onError: ErrorHandlingMode.Null),
            cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "errorHandlingMode": "NULL"
              }
            }
            """);
    }

    [Fact]
    public async Task Get_GraphQL_Query_With_RequestUri()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.GetAsync(query, new Uri(CreateUrl("/graphql")), cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Get_GraphQL_Query_With_RequestUriString()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.GetAsync(query, CreateUrl("/graphql"), cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Get_GraphQL_Query_With_BaseAddress()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.GetAsync(query, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Get_GraphQL_Query_With_Variables_With_RequestUri()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };

        var requestUri = new Uri(CreateUrl("/graphql"));

        // act
        var response = await client.GetAsync(query, variables, requestUri, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Get_GraphQL_Query_With_Variables_With_RequestUriString()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };

        var requestUri = CreateUrl("/graphql");

        // act
        var response = await client.GetAsync(query, variables, requestUri, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Get_GraphQL_Query_With_Variables_With_BaseAddress()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };

        // act
        var response = await client.GetAsync(query, variables, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Get_GraphQL_Query_With_OperationName()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        var operation = new OperationRequest(
            """
            query A($episode: Episode!) {
              hero(episode: $episode) {
                A: name
              }
            }

            query B($episode: Episode!) {
              hero(episode: $episode) {
                B: name
              }
            }
            """,
            operationName: "B",
            variables: new Dictionary<string, object?> { ["episode"] = "JEDI" });

        var requestUri = new Uri(CreateUrl("/graphql"));

        // act
        var response = await client.GetAsync(operation, requestUri, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "B": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Get_GraphQL_Query_With_OnError()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = ServerFactory.Create(
            services => services
                .AddRouting()
                .AddGraphQLServer()
                .UseRequest(next => async context =>
                {
                    context.ContextData["mode"] = context.Request.ErrorHandlingMode;

                    await next(context);
                })
                .UseDefaultPipeline()
                .AddQueryType(desc =>
                {
                    desc.Name("Query");

                    desc.Field("errorHandlingMode")
                        .Resolve(ctx => (ErrorHandlingMode?)ctx.ContextData["mode"]);
                }),
            app => app
                .UseRouting()
                .UseEndpoints(e => e.MapGraphQL()));
        var httpClient = server.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query {
              errorHandlingMode
            }
            """;

        // act
        var response = await client.GetAsync(
            new OperationRequest(query, onError: ErrorHandlingMode.Null),
            cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "errorHandlingMode": "NULL"
              }
            }
            """);
    }

    [Fact]
    public async Task Post_Subscription_Over_SSE()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));

        const string subscriptionRequest =
            """
            subscription {
              onReview(episode: JEDI) {
                stars
              }
            }
            """;

        var mutationRequest = new OperationRequest(
            """
            mutation CreateReviewForEpisode(
                $ep: Episode!, $review: ReviewInput!) {
                createReview(episode: $ep, review: $review) {
                    stars
                    commentary
                }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["ep"] = "JEDI",
                ["review"] = new Dictionary<string, object?>
                {
                    ["stars"] = 5,
                    ["commentary"] = "This is a great movie!"
                }
            });

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        var subscriptionResponse = await client.PostAsync(subscriptionRequest, cts.Token);
        var mutationResponse = await client.PostAsync(mutationRequest, cts.Token);

        mutationResponse.EnsureSuccessStatusCode();

        // assert
        await foreach (var result in subscriptionResponse.ReadAsResultStreamAsync().WithCancellation(cts.Token))
        {
            result.MatchInlineSnapshot(
                """
                {
                  "data": {
                    "onReview": {
                      "stars": 5
                    }
                  }
                }
                """);
            break;
        }
    }

    [Fact]
    public async Task Get_Subscription_Over_SSE()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));

        const string subscriptionRequest =
            """
            subscription {
              onReview(episode: JEDI) {
                stars
              }
            }
            """;

        var mutationRequest = new OperationRequest(
            """
            mutation CreateReviewForEpisode(
                $ep: Episode!, $review: ReviewInput!) {
                createReview(episode: $ep, review: $review) {
                    stars
                    commentary
                }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["ep"] = "JEDI",
                ["review"] = new Dictionary<string, object?>
                {
                    ["stars"] = 5,
                    ["commentary"] = "This is a great movie!"
                }
            });

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        var subscriptionResponse = await client.GetAsync(subscriptionRequest, cts.Token);
        var mutationResponse = await client.PostAsync(mutationRequest, cts.Token);

        mutationResponse.EnsureSuccessStatusCode();

        // assert
        var canceled = false;
        try
        {
            await foreach (var result in subscriptionResponse.ReadAsResultStreamAsync().WithCancellation(cts.Token))
            {
                result.MatchInlineSnapshot(
                    """
                    {
                      "data": {
                        "onReview": {
                          "stars": 5
                        }
                      }
                    }
                    """);
                await cts.CancelAsync();
            }
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }

        Assert.True(canceled, "Cancellation was received.");
    }

    [Fact]
    public async Task Get_Subscription_Over_SSE_With_Errors()
    {
        // arrange
        var snapshot = new Snapshot();

        using var cts = TestEnvironment.CreateCancellationTokenSource();
        using var server = ServerFactory.Create(
            services => services
                .AddRouting()
                .AddGraphQLServer()
                .AddHttpResponseFormatter()
                .AddQueryType(desc =>
                {
                    desc.Name("Query");

                    desc.Field("foo")
                        .Type<StringType>()
                        .Resolve(_ => new ValueTask<object?>("bar"));
                })
                .AddSubscriptionType<ErrorSubscription>(),
            app => app
                .UseRouting()
                .UseEndpoints(e => e.MapGraphQL()));

        var httpClient = server.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));

        const string subscriptionRequest =
            """
            subscription {
              onError
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        var subscriptionResponse = await client.PostAsync(subscriptionRequest, cts.Token);

        // assert
        await foreach (var result in subscriptionResponse.ReadAsResultStreamAsync().WithCancellation(cts.Token))
        {
            snapshot.Add(result);
        }

        await snapshot.MatchMarkdownAsync(cts.Token);
    }

    [Fact]
    public async Task Query_Should_ReturnResult_When_RequestUriIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var httpClient = testServer.CreateClient();

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.QueryAsync(
            query,
            new Uri(CreateUrl("/graphql")),
            cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Query_Should_ReturnResult_When_RequestUriStringIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var httpClient = testServer.CreateClient();

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.QueryAsync(
            query,
            CreateUrl("/graphql"),
            cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Query_Should_ReturnResult_When_BaseAddressIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));

        const string query =
            """
            query {
              hero(episode: JEDI) {
                name
              }
            }
            """;

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.QueryAsync(query, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Query_Should_ApplyVariables_When_RequestUriIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };
        var requestUri = new Uri(CreateUrl("/graphql"));

        // act
        using var response = await client.QueryAsync(
            query,
            variables,
            requestUri,
            cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Query_Should_ApplyVariables_When_RequestUriStringIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };

        // act
        using var response = await client.QueryAsync(
            query,
            variables,
            CreateUrl("/graphql"),
            cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Query_Should_ApplyVariables_When_BaseAddressIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));
        var client = new DefaultGraphQLHttpClient(httpClient);

        const string query =
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """;

        var variables = new Dictionary<string, object?> { ["episode"] = "JEDI" };

        // act
        using var response = await client.QueryAsync(query, variables, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {
                  "name": "R2-D2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Query_Should_ExecuteEachVariableSet_When_RequestUriIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var client = new DefaultGraphQLHttpClient(testServer.CreateClient());

        // act
        using var response = await client.QueryAsync(
            CreateHeroVariableBatch(),
            new Uri(CreateUrl("/graphql")),
            cts.Token);

        // assert
        await AssertVariableBatchResultsAsync(response, cts.Token);
    }

    [Fact]
    public async Task Query_Should_ExecuteEachVariableSet_When_RequestUriStringIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var client = new DefaultGraphQLHttpClient(testServer.CreateClient());

        // act
        using var response = await client.QueryAsync(
            CreateHeroVariableBatch(),
            CreateUrl("/graphql"),
            cts.Token);

        // assert
        await AssertVariableBatchResultsAsync(response, cts.Token);
    }

    [Fact]
    public async Task Query_Should_ExecuteEachVariableSet_When_BaseAddressIsGiven()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateQueryServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));
        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        using var response = await client.QueryAsync(CreateHeroVariableBatch(), cts.Token);

        // assert
        await AssertVariableBatchResultsAsync(response, cts.Token);
    }

    [Fact]
    public async Task Query_Should_SendQueryMethodWithJsonBody_When_RequestIsBuilt()
    {
        // arrange
        var handler = new RecordingHttpMessageHandler();
        var httpClient = new HttpClient(handler);
        var client = new DefaultGraphQLHttpClient(httpClient);
        var request = new GraphQLHttpRequest(
            new OperationRequest("{ __typename }"),
            new Uri("http://localhost:5000/graphql"))
        {
            Method = GraphQLHttpMethod.Query
        };

        // act
        using var response = await client.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("QUERY", handler.LastRequest?.Method.Method);
        Assert.Equal(
            "application/json; charset=utf-8",
            handler.LastRequest?.Content?.Headers.ContentType?.ToString());
        Assert.NotNull(handler.LastBody);
        using var body = JsonDocument.Parse(handler.LastBody);
        Assert.Equal("{ __typename }", body.RootElement.GetProperty("query").GetString());
    }

    [Fact]
    public async Task Query_Should_Throw_When_BodyIsOperationBatch()
    {
        // arrange
        var httpClient = new HttpClient();
        var client = new DefaultGraphQLHttpClient(httpClient);
        var batch = new OperationBatchRequest(
            [
                new OperationRequest("query a { __typename }"),
                new OperationRequest("query b { __typename }")
            ]);
        var request = new GraphQLHttpRequest(batch, new Uri("http://localhost:5000/graphql"))
        {
            Method = GraphQLHttpMethod.Query
        };

        async Task Act() => await client.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(Act);

        // assert
        Assert.Equal(
            "The request body must be of type 'OperationRequest' or 'VariableBatchRequest' for "
            + "HTTP QUERY requests.",
            exception.Message);
    }

    [Fact]
    public async Task Query_Should_Throw_When_FileUploadsAreEnabled()
    {
        // arrange
        var httpClient = new HttpClient();
        var client = new DefaultGraphQLHttpClient(httpClient);
        var request = new GraphQLHttpRequest(
            new OperationRequest("{ __typename }"),
            new Uri("http://localhost:5000/graphql"))
        {
            Method = GraphQLHttpMethod.Query,
            EnableFileUploads = true
        };

        async Task Act() => await client.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        // act
        var exception = await Assert.ThrowsAsync<NotSupportedException>(Act);

        // assert
        Assert.Equal(
            "File uploads are not supported for HTTP QUERY requests.",
            exception.Message);
    }

    [Theory]
    [InlineData((string?)null)]
    [InlineData("application/pdf")]
    [InlineData("text/plain; charset=utf-8")]
    public async Task Post_GraphQL_FileUpload(string? contentType)
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5000));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        var stream = new MemoryStream("abc"u8.ToArray());

        var operation = new OperationRequest(
            """
            query ($upload: Upload!) {
              singleInfoUpload(file: $upload) {
                name
                content
                contentType
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["upload"] = new FileReference(() => stream, "test.txt", contentType)
            });

        var requestUri = new Uri(CreateUrl("/upload"));

        var request = new GraphQLHttpRequest(operation, requestUri)
        {
            Method = GraphQLHttpMethod.Post,
            EnableFileUploads = true
        };

        // act
        var response = await client.SendAsync(request, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            $$$"""
               {
                 "data": {
                   "singleInfoUpload": {
                     "name": "test.txt",
                     "content": "abc",
                     "contentType": "{{{contentType}}}"
                   }
                 }
               }
               """);
    }

    [Theory]
    [InlineData((string?)null)]
    [InlineData("application/pdf")]
    public async Task Post_GraphQL_FileUpload_With_ObjectValueNode(string? contentType)
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5000));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        var client = new DefaultGraphQLHttpClient(httpClient);

        var stream = new MemoryStream("abc"u8.ToArray());

        var operation = new OperationRequest(
            """
            query ($upload: Upload!) {
              singleInfoUpload(file: $upload) {
                name
                content
                contentType
              }
            }
            """,
            null,
            null,
            null,
            variables: new ObjectValueNode(
                new ObjectFieldNode(
                    "upload",
                    new FileReferenceNode(() => stream, "test.txt", contentType))),
            extensions: null);

        var requestUri = new Uri(CreateUrl("/upload"));

        var request = new GraphQLHttpRequest(operation, requestUri)
        {
            Method = GraphQLHttpMethod.Post,
            EnableFileUploads = true
        };

        // act
        var response = await client.SendAsync(request, cts.Token);

        // assert
        using var body = await response.ReadAsResultAsync(cts.Token);
        body.MatchInlineSnapshot(
            $$$"""
               {
                 "data": {
                   "singleInfoUpload": {
                     "name": "test.txt",
                     "content": "abc",
                     "contentType": "{{{contentType}}}"
                   }
                 }
               }
               """);
    }

    [Fact]
    public async Task Post_Subscription_Over_JsonLines()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var testServer = CreateStarWarsServer();
        var httpClient = testServer.CreateClient();
        httpClient.BaseAddress = new Uri(CreateUrl("/graphql"));

        var subscriptionRequest = new GraphQLHttpRequest(
            new OperationRequest(
                """
                subscription {
                  onReview(episode: JEDI) {
                    stars
                  }
                }
                """))
        { Method = GraphQLHttpMethod.Post, Accept = GraphQLHttpRequest.GraphQLOverHttp };

        var mutationRequest = new OperationRequest(
            """
            mutation CreateReviewForEpisode(
                $ep: Episode!, $review: ReviewInput!) {
                createReview(episode: $ep, review: $review) {
                    stars
                    commentary
                }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["ep"] = "JEDI",
                ["review"] = new Dictionary<string, object?>
                {
                    ["stars"] = 5,
                    ["commentary"] = "This is a great movie!"
                }
            });

        var client = new DefaultGraphQLHttpClient(httpClient);

        // act
        var subscriptionResponse = await client.SendAsync(subscriptionRequest, cts.Token);
        var mutationResponse = await client.PostAsync(mutationRequest, cts.Token);

        mutationResponse.EnsureSuccessStatusCode();

        // assert
        await foreach (var result in subscriptionResponse.ReadAsResultStreamAsync().WithCancellation(cts.Token))
        {
            result.MatchInlineSnapshot(
                """
                {
                  "data": {
                    "onReview": {
                      "stars": 5
                    }
                  }
                }
                """);
            break;
        }
    }

    [Fact]
    public async Task ReadAsResult_Application_GraphQL_Response_Json_Response()
    {
        // arrange
        var handler = new MockHttpMessageHandler(
            """
            {
              "data": {
                "number": 0
              }
            }
            """,
            "application/graphql-response+json");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var document = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);

        // assert
        var number = document.Data.GetProperty("number").GetInt32();

        Assert.Equal(0, number);
    }

    [Fact]
    public async Task ReadAsResult_Application_Json_Response()
    {
        // arrange
        var handler = new MockHttpMessageHandler(
            """
            {
              "data": {
                "number": 0
              }
            }
            """,
            "application/json");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var document = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);

        // assert
        var number = document.Data.GetProperty("number").GetInt32();

        Assert.Equal(0, number);
    }

    [Fact]
    public async Task ReadAsResultStream_Single_Application_GraphQL_Response_Json_Response()
    {
        // arrange
        var handler = new MockHttpMessageHandler(
            """
            {
              "data": {
                "number": 0
              }
            }
            """,
            "application/graphql-response+json");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();

            Assert.Equal(count, number);

            count++;
        }

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Single_Application_Json_Response()
    {
        // arrange
        var handler = new MockHttpMessageHandler(
            """
            {
              "data": {
                "number": 0
              }
            }
            """,
            "application/json");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();

            Assert.Equal(count, number);

            count++;
        }

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Single_Application_Json_Apollo_Request_Batching_Response()
    {
        // arrange
        var handler = new MockHttpMessageHandler(
            """
            [
              {
                "data": {
                  "number": 0
                }
              }
            ]
            """,
            "application/json");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationBatchRequest(
        [
            new OperationRequest("{ number }")
        ]);
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();

            Assert.Equal(count, number);

            count++;
        }

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Multi_Application_Json_Apollo_Request_Batching_Response()
    {
        // arrange
        var handler = new MockHttpMessageHandler(
            """
            [
              {
                "data": {
                  "number": 0
                }
              },
              {
                "data": {
                  "number": 1
                }
              }
            ]
            """,
            "application/json");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationBatchRequest(
        [
            new OperationRequest("{ number }"),
            new OperationRequest("{ number }")
        ]);
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();

            Assert.Equal(count, number);

            count++;
        }

        Assert.Equal(2, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Single_Application_Json_Lines_Response()
    {
        // arrange
        var ms = new MemoryStream();
        var sw = new StreamWriter(ms);
        sw.Write("{\"data\":{\"number\":0}}");
        sw.Write('\n');
        sw.Flush();
        ms.Position = 0;

        var handler = new MockHttpMessageHandler(
            ms,
            "application/jsonl");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new VariableBatchRequest(
            "{ number }",
            variables:
            [
                new Dictionary<string, object?>()
            ]);
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();

            Assert.Equal(count, number);

            count++;
        }

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Multi_Application_Json_Lines_Response()
    {
        // arrange
        var ms = new MemoryStream();
        var sw = new StreamWriter(ms);
        sw.Write("{\"data\":{\"number\":0}}");
        sw.Write('\n');
        sw.Write("{\"data\":{\"number\":1}}");
        sw.Write('\n');
        sw.Flush();
        ms.Position = 0;

        var handler = new MockHttpMessageHandler(
            ms,
            "application/jsonl");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new VariableBatchRequest(
            "{ number }",
            variables:
            [
                new Dictionary<string, object?>(),
                new Dictionary<string, object?>()
            ]);
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();

            Assert.Equal(count, number);

            count++;
        }

        Assert.Equal(2, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Single_Text_Event_Stream_Response()
    {
        // arrange
        var ms = new MemoryStream();
        var sw = new StreamWriter(ms);
        sw.Write("event: next");
        sw.Write('\n');
        sw.Write("data: {\"data\":{\"number\":0}}");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: complete");
        sw.Write('\n');
        sw.Write('\n');
        sw.Flush();
        ms.Position = 0;

        var handler = new MockHttpMessageHandler(
            ms,
            "text/event-stream");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();

            Assert.Equal(count, number);

            count++;
        }

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Multi_Text_Event_Stream_Response()
    {
        // arrange
        var ms = new MemoryStream();
        var sw = new StreamWriter(ms);
        sw.Write("event: next");
        sw.Write('\n');
        sw.Write("data: {\"data\":{\"number\":0}}");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: next");
        sw.Write('\n');
        sw.Write("data: {\"data\":{\"number\":1}}");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: complete");
        sw.Write('\n');
        sw.Write('\n');
        sw.Flush();
        ms.Position = 0;

        var handler = new MockHttpMessageHandler(
            ms,
            "text/event-stream");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();

            Assert.Equal(count, number);

            count++;
        }

        Assert.Equal(2, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Text_Event_Stream_Multi_Line_Data()
    {
        // arrange
        // The event payload is split across several data lines that are joined with a single line feed.
        var ms = new MemoryStream();
        var sw = new StreamWriter(ms);
        sw.Write("event: next");
        sw.Write('\n');
        sw.Write("data: {\"data\":");
        sw.Write('\n');
        sw.Write("data: {\"number\":42}");
        sw.Write('\n');
        sw.Write("data: }");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: complete");
        sw.Write('\n');
        sw.Write('\n');
        sw.Flush();
        ms.Position = 0;

        var handler = new MockHttpMessageHandler(ms, "text/event-stream");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();
            Assert.Equal(42, number);
            count++;
        }

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Text_Event_Stream_With_KeepAlive_Comments()
    {
        // arrange
        // Keep-alive comment blocks appear before, between, and after the events and are ignored.
        var ms = new MemoryStream();
        var sw = new StreamWriter(ms);
        sw.Write(": ping");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: next");
        sw.Write('\n');
        sw.Write("data: {\"data\":{\"number\":0}}");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write(": ping");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: next");
        sw.Write('\n');
        sw.Write("data: {\"data\":{\"number\":1}}");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: complete");
        sw.Write('\n');
        sw.Write('\n');
        sw.Flush();
        ms.Position = 0;

        var handler = new MockHttpMessageHandler(ms, "text/event-stream");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var document in stream)
        {
            var number = document.Data.GetProperty("number").GetInt32();
            Assert.Equal(count, number);
            count++;
        }

        Assert.Equal(2, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Text_Event_Stream_Unknown_Event_With_Data_Is_Ignored()
    {
        // arrange
        // An event name that is neither "next" nor "complete" is not part of the GraphQL over SSE
        // protocol and is ignored, even when it carries data.
        var ms = new MemoryStream();
        var sw = new StreamWriter(ms);
        sw.Write("event: foo");
        sw.Write('\n');
        sw.Write("data: {\"data\":{\"number\":0}}");
        sw.Write('\n');
        sw.Write('\n');
        sw.Flush();
        ms.Position = 0;

        var handler = new MockHttpMessageHandler(ms, "text/event-stream");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var count = 0;

        await foreach (var _ in stream)
        {
            count++;
        }

        Assert.Equal(0, count);
    }

    [Fact]
    public async Task ReadAsResultStream_Text_Event_Stream_Complete_With_Empty_Data_Ends_Stream()
    {
        // arrange
        // A complete event with an empty data field ends the stream before the next event.
        var ms = new MemoryStream();
        var sw = new StreamWriter(ms);
        sw.Write("event: next");
        sw.Write('\n');
        sw.Write("data: {\"data\":{\"number\":0}}");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: complete");
        sw.Write('\n');
        sw.Write("data:");
        sw.Write('\n');
        sw.Write('\n');
        sw.Write("event: next");
        sw.Write('\n');
        sw.Write("data: {\"data\":{\"number\":1}}");
        sw.Write('\n');
        sw.Write('\n');
        sw.Flush();
        ms.Position = 0;

        var handler = new MockHttpMessageHandler(ms, "text/event-stream");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(
            operationRequest,
            new Uri("http://localhost:5000/graphql"));

        // act
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ReadAsResultStreamAsync();

        // assert
        var numbers = new List<int>();

        await foreach (var document in stream)
        {
            numbers.Add(document.Data.GetProperty("number").GetInt32());
        }

        Assert.Equal(0, Assert.Single(numbers));
    }

    [Fact]
    public async Task Post_Variables_Do_Not_Escape_Apostrophe_To_Unicode()
    {
        // arrange
        var handler = new CapturingRequestHttpMessageHandler();
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest(
            "mutation($input: String!) { updateDescription(input: $input) }",
            variables: new Dictionary<string, object?>
            {
                ["input"] = "Bill Curry's lamp"
            });

        // act
        using var response = await client.PostAsync(
            operationRequest,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(handler.LastBody);
        Assert.Contains("Bill Curry's lamp", handler.LastBody);
        Assert.DoesNotContain("\\u0027", handler.LastBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Post_Long_Description_Does_Not_Throw_And_RoundTrips()
    {
        // arrange
        var handler = new CapturingRequestHttpMessageHandler();
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        const string description =
            "Now available in three new luminous pastel colors, Bill Curry\u2019s mushroom-shaped Obello Lamp "
            + "continues its journey. Celebrated for his bold use of color and inventive Space Age forms, the "
            + "American designer first created the lamp in 1971. After its reintroduction by GUBI in 2022, in "
            + "the color of frosted glass, the design returns in a trio of luminous pastels, each finished with "
            + "a glossy finish that accentuates its sculptural silhouette. Balancing softness with warmth, this "
            + "palette extends Curry\u2019s legacy with a fresh, contemporary expression. It's still iconic.";

        var operationRequest = new OperationRequest(
            "mutation($description: String!) { updateDescription(description: $description) }",
            variables: new Dictionary<string, object?>
            {
                ["description"] = description
            });

        // act
        using var response = await client.PostAsync(
            operationRequest,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(handler.LastBody);
        Assert.DoesNotContain("\\u0027", handler.LastBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\\u2019", handler.LastBody, StringComparison.OrdinalIgnoreCase);

        using var body = JsonDocument.Parse(handler.LastBody);
        var serializedDescription = body.RootElement
            .GetProperty("variables")
            .GetProperty("description")
            .GetString();

        Assert.Equal(description, serializedDescription);
    }

    [Theory]
    [InlineData("text/event-stream", ":\n\n")]
    [InlineData("application/jsonl", " \n")]
    public async Task ReadAsResultStream_Should_ThrowTimeoutException_When_StreamGoesSilent(
        string contentType,
        string keepAlive)
    {
        // arrange
        var handler = new MockHttpMessageHandler(new ScriptedStream([keepAlive]), contentType);
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // act
        var exception = await Assert.ThrowsAsync<TimeoutException>(
            async () =>
            {
                await foreach (var _ in result.ReadAsResultStreamAsync(TimeSpan.FromMilliseconds(500))
                    .WithCancellation(TestContext.Current.CancellationToken))
                {
                }
            });

        // assert
        Assert.Equal(
            "No data (including keep-alive messages) was received on the response stream "
            + "within the configured read timeout of 0.5 seconds.",
            exception.Message);
    }

    [Theory]
    [InlineData("text/event-stream", ":\n\n", "event: next\ndata: {\"data\":{\"number\":1}}\n\n")]
    [InlineData("application/jsonl", " \n", "{\"data\":{\"number\":1}}\n")]
    public async Task ReadAsResultStream_Should_ReturnResult_When_KeepAlivesArriveWithinReadTimeout(
        string contentType,
        string keepAlive,
        string payload)
    {
        // arrange
        // every chunk arrives 100 ms on the fake clock after it is read for, so the keep-alives span
        // three read timeout windows before the result arrives
        var time = new FakeTimeProvider();
        var body = new ScriptedStream(
            Enumerable.Repeat(keepAlive, 15).Append(payload),
            (time, TimeSpan.FromMilliseconds(100)),
            stallAtEnd: false);
        using var message = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
        var readTimeout = TimeSpan.FromMilliseconds(500);
        IAsyncEnumerable<OperationResult> results = contentType == "text/event-stream"
            ? new SseReader(message, readTimeout, time)
            : new JsonLinesReader(message, readTimeout, time);

        // act
        var numbers = new List<int>();

        await foreach (var document in results.WithCancellation(TestContext.Current.CancellationToken))
        {
            numbers.Add(document.Data.GetProperty("number").GetInt32());
        }

        // assert
        Assert.Equal([1], numbers);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task ReadAsResultStream_Should_ThrowArgumentOutOfRangeException_When_ReadTimeoutIsInvalid(
        int milliseconds)
    {
        // arrange
        var handler = new MockHttpMessageHandler(new ScriptedStream([]), "text/event-stream");
        using var client = new DefaultGraphQLHttpClient(new HttpClient(handler));

        var operationRequest = new OperationRequest("{ number }");
        var request = new GraphQLHttpRequest(operationRequest, new Uri("http://localhost:5000/graphql"));
        using var result = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // act
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => result.ReadAsResultStreamAsync(TimeSpan.FromMilliseconds(milliseconds)));

        // assert
        Assert.Equal("readTimeout", exception.ParamName);
    }

    private sealed class MockHttpMessageHandler(Stream responseStream, string contentType)
        : HttpMessageHandler
    {
        public MockHttpMessageHandler(string responseContent, string contentType)
            : this(new MemoryStream(Encoding.UTF8.GetBytes(responseContent)), contentType)
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(responseStream)
            };
            response.Content.Headers.Add("Content-Type", contentType + "; charset=utf-8");
            return Task.FromResult(response);
        }
    }

    private sealed class CustomHttpClientHandler(HttpStatusCode? httpStatusCode = null)
        : HttpClientHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (httpStatusCode.HasValue)
            {
                return Task.FromResult(new HttpResponseMessage(httpStatusCode.Value));
            }

            throw new Exception("Something went wrong");
        }
    }

    private sealed class CapturingRequestHttpMessageHandler : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "data": {
                        "__typename": "Mutation"
                      }
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }

    public class ErrorSubscription
    {
        public async IAsyncEnumerable<string> CreateStream()
        {
            yield return "hello1";

            yield return "hello2";

            await Task.Delay(1000);

            throw new Exception("Boom!");
        }

        [Subscribe(With = nameof(CreateStream))]
        public string OnError([EventMessage] string message)
            => message;
    }

    private TestServer CreateQueryServer()
        => CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.EnableQueryRequests = true));

    private static VariableBatchRequest CreateHeroVariableBatch()
        => new(
            """
            query($episode: Episode!) {
              hero(episode: $episode) {
                name
              }
            }
            """,
            variables:
            [
                new Dictionary<string, object?> { ["episode"] = "NEW_HOPE" },
                new Dictionary<string, object?> { ["episode"] = "EMPIRE" }
            ]);

    private static async Task AssertVariableBatchResultsAsync(
        GraphQLHttpResponse response,
        CancellationToken cancellationToken)
    {
        Assert.Equal("QUERY", response.HttpResponseMessage.RequestMessage?.Method.Method);

        var results = new List<(int?, string?)>();

        await foreach (var result in response.ReadAsResultStreamAsync()
            .WithCancellation(cancellationToken))
        {
            using (result)
            {
                var name = result.Data.GetProperty("hero").GetProperty("name").GetString();
                results.Add((result.VariableIndex, name));
            }
        }

        Assert.Collection(
            results.OrderBy(result => result.Item1),
            result => Assert.Equal((0, "R2-D2"), result),
            result => Assert.Equal((1, "Luke Skywalker"), result));
    }

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"data":{"__typename":"Query"}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }

    /// <summary>
    /// Returns each chunk in its own read, then ends or stalls until the read is canceled. With a pace, every
    /// chunk arrives after the delay of the pace, which the read waits for on the fake clock of the pace.
    /// </summary>
    private sealed class ScriptedStream(
        IEnumerable<string> chunks,
        (FakeTimeProvider Time, TimeSpan Delay)? pace = null,
        bool stallAtEnd = true)
        : Stream
    {
        private readonly Queue<byte[]> _chunks = new(chunks.Select(Encoding.UTF8.GetBytes));
        private byte[]? _current;
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (_current is null)
            {
                if (!_chunks.TryDequeue(out _current))
                {
                    if (stallAtEnd)
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }

                    return 0;
                }

                _offset = 0;

                if (pace is { } paced)
                {
                    // the clock runs while the read waits; a read that was cancelled meanwhile gets no data
                    paced.Time.Advance(paced.Delay);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            if (buffer.Length == 0)
            {
                return 0;
            }

            var length = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, length).CopyTo(buffer);
            _offset += length;

            if (_offset == _current.Length)
            {
                _current = null;
            }

            return length;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
