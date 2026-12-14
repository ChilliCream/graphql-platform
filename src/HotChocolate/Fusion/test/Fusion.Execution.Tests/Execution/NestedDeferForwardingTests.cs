using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Execution;

public sealed class NestedDeferForwardingTests : FusionTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExecuteAsync_Should_DeliverDetails_When_OuterLookupNeedsAncestorContext(bool parsed)
        => ProbeAsync(Snapshot.Create(), direct: false, aliasFirst: false, "EUR", single: false, parsed: parsed);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExecuteAsync_Should_DeliverDetails_When_InnerTupleNeedsAncestorContext(bool parsed)
        => ProbeAsync(Snapshot.Create(), direct: true, aliasFirst: false, "EUR", single: false, parsed: parsed);

    [Theory]
    [InlineData(false, "EUR")]
    [InlineData(false, "JPY")]
    [InlineData(true, "EUR")]
    [InlineData(true, "JPY")]
    public Task ExecuteAsync_Should_IsolateTheDeferredAlias_When_SiblingOrderChanges(bool aliasFirst, string currency)
        => ProbeAsync(Snapshot.Create(), direct: true, aliasFirst, currency, single: false, siblingAlias: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExecuteAsync_Should_DistinguishNullAndOmittedAncestorContext_OnSequentialRequests(bool parsed)
        => ProbeAsync(Snapshot.Create(), direct: true, aliasFirst: false, "EUR", single: false, parsed: parsed,
            checkContextLifetime: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExecuteAsync_Should_DeliverDetails_When_ThereIsOnlyOneDeliveryBoundary(bool direct)
        => ProbeAsync(Snapshot.Create(), direct, aliasFirst: false, "EUR", single: true);

    [Fact]
    public Task ExecuteAsync_Should_DeliverNonContextNestedArguments()
        => ProbeAsync(Snapshot.Create(), direct: false, aliasFirst: false, "EUR", single: false,
            nonContext: true);

    private async Task ProbeAsync(
        Snapshot snapshot, bool direct, bool aliasFirst, string currency, bool single,
        bool nonContext = false, bool parsed = false, bool siblingAlias = false, bool checkContextLifetime = false)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var schemas = ReducedSchemas(direct, nonContext);
        if (checkContextLifetime)
        {
            for (var i = 0; i < schemas.Length; i++)
            {
                schemas[i] = schemas[i].Replace("currency: String!", "currency: String", StringComparison.Ordinal);
            }
        }

        var marketCurrency = (string?)currency;
        var omitCurrency = false;
        var calls = new ConcurrentQueue<string>();
        var services = new ServiceCollection();
        var schemaDocument = ComposeSchemaDocument(schemas);
        var gateway = services.AddGraphQLGateway().AddInMemoryConfiguration(schemaDocument);
        gateway.UseDefaultPipeline().UseRequest(
            (factoryContext, next) =>
            {
                var parser = new JsonOperationPlanParser(
                    factoryContext.SchemaServices.GetRequiredService<OperationCompiler>(),
                    factoryContext.SchemaServices.GetRequiredService<IPolicyResolver>());
                var formatter = new JsonOperationPlanFormatter();
                return context =>
                {
                    if (parsed)
                    {
                        var planText = formatter.Format(context.GetOperationPlan()!);
                        context.SetOperationPlan(parser.Parse(Encoding.UTF8.GetBytes(planText)));
                    }

                    return next(context);
                };
            },
            before: WellKnownRequestMiddleware.OperationExecutionMiddleware,
            allowMultiple: true);

        var servers = new List<TestServer>();
        foreach (var schema in schemas)
        {
            var name = schema[8..schema.IndexOf('\n')].Trim();
            var source = CreateSourceSchema(name, builder =>
            {
                builder.AddSourceSchemaDefaults()
                    .AddType<Lookup>()
                    .AddType<EntityKey>()
                    .AddType<HotChocolate.Types.Composite.Internal>()
                    .AddType<Require>()
                    .AddType<Context>()
                    .AddType<Shareable>()
                    .AddType<External>()
                    .AddDocumentFromString(schema);

                switch (name)
                {
                    case "catalog":
                        builder.AddResolver("Query", "product", ctx => Record("catalog product", ctx.ArgumentValue<string>("id")))
                            .AddResolver("Product", "id", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "name", ctx => $"Product-{ctx.Parent<string>()}");
                        break;
                    case "market":
                        builder.AddResolver("Query", "marketName", _ => "Market")
                            .AddResolver("Query", "currency", _ => Record("market currency", marketCurrency));
                        break;
                    case "firstKey":
                        builder.AddResolver("Query", "productById", ctx => Record("firstKey lookup", ctx.ArgumentValue<string>("id")))
                            .AddResolver("Product", "id", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "key1", ctx => $"K1-{ctx.Parent<string>()}");
                        break;
                    case "secondKey":
                        builder.AddResolver("Query", "productByKey1", ctx => Record("secondKey lookup", ctx.ArgumentValue<string>("key1")))
                            .AddResolver("Product", "key1", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "key2", ctx => $"K2-{ctx.Parent<string>()}");
                        break;
                    case "plainSku":
                        var useId = direct || nonContext;
                        builder.AddResolver("Query", useId ? "productById" : "productByKey2",
                                ctx => Record("plainSku lookup", ctx.ArgumentValue<string>(useId ? "id" : "key2")))
                            .AddResolver("Product", useId ? "id" : "key2", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "productSku", ctx => Record("plainSku sku", $"SKU-{ctx.Parent<string>()}"));
                        break;
                    case "contextualSku":
                        builder.AddResolver("Query", "currency", _ => Record("unexpected contextualSku currency", "WRONG"))
                            .AddResolver("Query", "productById", ctx => Record("contextualSku lookup", ctx.ArgumentValue<string>("id")))
                            .AddResolver("Product", "id", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "productSku", ctx => Record("contextualSku sku",
                                $"SKU-{ctx.ArgumentValue<string>("currency")}-{ctx.Parent<string>()}"));
                        break;
                    case "reviews":
                        builder.AddResolver("Query", "currency", _ => Record("unexpected reviews currency", "WRONG"))
                            .AddResolver("Query", "productById", ctx => Record("reviews lookup", ctx.ArgumentValue<string>("id")))
                            .AddResolver("Product", "id", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "reviews", ctx => new[] { Record("outer", $"{ctx.Parent<string>()}/{ctx.ArgumentValue<string>("sku")}") })
                            .AddResolver("Product", "summary", ctx => Record("inner",
                                $"{ctx.Parent<string>()}/{ctx.ArgumentValue<string>("sku")}/{(direct ? ctx.ArgumentValue<string?>("currency") ?? "null" : "indirect")}"));
                        break;
                }
            });
            servers.Add(source);
            services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(source.CreateHandler)
                .AddHttpMessageHandler(() => new CaptureRequests(name, calls, () => omitCurrency && name == "market"));
            gateway.AddHttpClientConfiguration(name, new Uri("http://localhost/graphql"));
        }

        var query = Request(aliasFirst, siblingAlias)
            .Replace("{ summary }", "{ details: summary }", StringComparison.Ordinal);
        if (single)
        {
            query = query.Replace("... @defer(label: \"inner\") { details: summary }", "details: summary", StringComparison.Ordinal);
        }

        var request = OperationRequestBuilder.New().SetDocument(query).Build();
        var runs = new List<(string? Currency, bool Omitted, string[] Payloads, string[] Calls)>();
        var output = TestContext.Current.TestOutputHelper!;

        // act
        try
        {
            await using var provider = services.BuildServiceProvider();
            var executor = await provider.GetRequiredService<FusionRequestExecutorManager>()
                .GetExecutorAsync(cancellationToken: cancellationToken);
            if (checkContextLifetime)
            {
                await RunAsync(executor, "EUR", omit: false);
                await RunAsync(executor, null, omit: false);
                await RunAsync(executor, "WRONG", omit: true);
                await RunAsync(executor, "JPY", omit: false);
            }
            else
            {
                await RunAsync(executor, currency, omit: false);
            }
        }
        finally
        {
            foreach (var server in servers)
            {
                server.Dispose();
            }
        }

        // assert
        foreach (var run in runs)
        {
            var sku = direct || nonContext ? "SKU-1" : $"SKU-{run.Currency}-1";
            var outer = $"1/{sku}";
            var inner = $"{outer}/{(direct ? run.Currency ?? "null" : "indirect")}";
            var data = siblingAlias
                ? aliasFirst
                    ? "\"marketName\":\"Market\",\"other\":{\"name\":\"Product-2\"},\"product\":{\"name\":\"Product-1\"}"
                    : "\"product\":{\"name\":\"Product-1\"},\"other\":{\"name\":\"Product-2\"},\"marketName\":\"Market\""
                : "\"product\":{\"name\":\"Product-1\"},\"marketName\":\"Market\"";
            var initial = $$$"""{"data":{ {{{data}}} },"pending":[{"id":"0","path":["product"],"label":"outer"}],"hasNext":true}""";
            var outerPatch = single
                ? $$$"""{"incremental":[{"id":"0","data":{"reviews":["{{{outer}}}"],"details":"{{{inner}}}"}}],"completed":[{"id":"0"}],"hasNext":false}"""
                : $$$"""{"pending":[{"id":"1","path":["product"],"label":"inner"}],"incremental":[{"id":"0","data":{"reviews":["{{{outer}}}"]}}],"completed":[{"id":"0"}],"hasNext":true}""";
            var innerPatch = run.Omitted
                ? """{"completed":[{"id":"1"}],"hasNext":false}"""
                : $$$"""{"incremental":[{"id":"1","data":{"details":"{{{inner}}}"}}],"completed":[{"id":"1"}],"hasNext":false}""";

            string[] expected = single ? [initial, outerPatch] : [initial, outerPatch, innerPatch];
            Assert.Equal(expected.Length, run.Payloads.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                using var expectedPayload = JsonDocument.Parse(expected[i]);
                using var actualPayload = JsonDocument.Parse(run.Payloads[i]);
                snapshot.Clear().Add(JsonSerializer.Serialize(actualPayload.RootElement))
                    .MatchInline(JsonSerializer.Serialize(expectedPayload.RootElement));
            }
            Assert.Single(run.Calls, call => call == $"outer={outer}");
            Assert.Equal(run.Omitted ? 0 : 1, run.Calls.Count(call => call == $"inner={inner}"));
            Assert.Equal(run.Omitted ? 0 : 1, run.Calls.Count(call => call.StartsWith("HTTP reviews:", StringComparison.Ordinal)
                && call.Contains("details: summary", StringComparison.Ordinal)));
            Assert.Equal(single ? 1 : 2, run.Calls.Count(call => call.StartsWith("HTTP catalog:", StringComparison.Ordinal)
                && call.Contains("id: \\\"1\\\"", StringComparison.Ordinal)));
        }

        async Task RunAsync(IRequestExecutor executor, string? currentCurrency, bool omit)
        {
            marketCurrency = currentCurrency;
            omitCurrency = omit;
            calls.Clear();
            var payloads = new List<string>();
            await using var result = await executor.ExecuteAsync(request, cancellationToken);
            if (result is IResponseStream stream)
            {
                await foreach (var payload in stream.ReadResultsAsync().WithCancellation(cancellationToken))
                {
                    await using var response = payload;
                    payloads.Add(response.ToJson());
                }
            }
            else
            {
                payloads.Add(result.ToJson());
            }

            output.WriteLine(query);
            foreach (var call in calls)
            {
                output.WriteLine(call);
            }

            foreach (var payload in payloads)
            {
                output.WriteLine(payload);
            }

            runs.Add((currentCurrency, omit, [.. payloads], [.. calls]));
        }

        string? Record(string argument, string? value)
        {
            calls.Enqueue($"{argument}={value}");
            return value;
        }
    }

    private sealed class CaptureRequests(string schema, ConcurrentQueue<string> calls, Func<bool> omitCurrency) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is { } content)
            {
                calls.Enqueue($"HTTP {schema}: {await content.ReadAsStringAsync(cancellationToken)}");
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (omitCurrency())
            {
                var payload = await response.Content.ReadAsStringAsync(cancellationToken);
                var document = JsonNode.Parse(payload)!.AsObject();
                document["data"]!.AsObject().Remove("currency");
                response.Content.Dispose();
                response.Content = new StringContent(document.ToJsonString(), Encoding.UTF8, "application/json");
            }

            return response;
        }
    }

    private static string[] Schemas(bool directCurrency) =>
        [
            """
            # name: catalog
            type Query {
                product(id: ID!): Product @lookup
            }

            type Product @key(fields: "id") {
                id: ID!
                name: String!
            }
            """,
            """
            # name: market
            type Query @context(name: "tenant") {
                marketName: String!
                currency: String!
            }
            """,
            """
            # name: firstKey
            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                key1: ID! @shareable
            }
            """,
            """
            # name: secondKey
            type Query {
                productByKey1(key1: ID!): Product @lookup @internal
            }

            type Product @key(fields: "key1") {
                key1: ID! @shareable
                key2: ID! @shareable
            }
            """,
            """
            # name: plainSku
            type Query {
                productByKey2(key2: ID!): Product @lookup @internal
            }

            type Product @key(fields: "key2") {
                key2: ID! @shareable
                productSku: String! @shareable
            }
            """,
            """
            # name: contextualSku
            type Query @context(name: "tenant") {
                currency: String! @external
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                productSku(currency: String! @require(field: "$tenant.currency")): String! @shareable
            }
            """,
            """
            # name: reviews
            type Query @context(name: "tenant") {
                currency: String! @external
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                reviews(sku: String! @require(field: "productSku")): [String!]!
                summary(sku: String! @require(field: "productSku") CURRENCY_ARGUMENT): String!
            }
            """.Replace("CURRENCY_ARGUMENT", directCurrency
                ? "currency: String! @require(field: \"$tenant.currency\")"
                : string.Empty, StringComparison.Ordinal)
        ];

    private static string[] ReducedSchemas(bool direct, bool nonContext)
    {
        var full = Schemas(direct);
        if (!direct && !nonContext)
        {
            return full;
        }

        return
        [
            full[0],
            full[1],
            """
                  # name: plainSku
                  type Query {
                      productById(id: ID!): Product @lookup @internal
                  }

                  type Product @key(fields: "id") {
                      id: ID!
                      productSku: String! @shareable
                  }
                  """,
            full[6]
        ];
    }

    private static string Request(bool aliasFirst, bool alias)
    {
        const string anchor = """
            product(id: "1") {
                name
                ... @defer(label: "outer") {
                    reviews
                    ... @defer(label: "inner") { summary }
                }
            }
            """;
        var other = alias ? "other: product(id: \"2\") { name }" : "";
        return aliasFirst
            ? $"{{ marketName {other} {anchor} }}"
            : $"{{ {anchor} {other} marketName }}";
    }
}
