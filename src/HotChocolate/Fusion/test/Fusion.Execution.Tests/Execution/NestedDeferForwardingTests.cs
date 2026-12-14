using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ObjectValueNode = HotChocolate.Language.ObjectValueNode;
using StringValueNode = HotChocolate.Language.StringValueNode;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExecuteAsync_Should_DeliverDetails_When_InnerInputObjectNeedsAncestorContext(bool parsed)
        => ProbeAsync(Snapshot.Create(), direct: true, aliasFirst: false, "EUR", single: false,
            parsed: parsed, objectInput: true);

    [Theory]
    [InlineData("query($include: Boolean!) { label currency @include(if: $include) }", "$tenant.currency", false)]
    [InlineData("{ label currency }", "$tenant.currency", true)]
    [InlineData("{ label currency(region: 2) }", "$tenant.currency(region: 1)", false)]
    [InlineData("{ label currency(region: 1) }", "$tenant.currency(region: 1)", true)]
    [InlineData("{ label other: currency }", "$tenant.currency", false)]
    [InlineData("{ currency: label }", "$tenant.currency", false)]
    public void SelectsDeferredContext_Should_RequireActiveSelectionWithMatchingIdentity(
        string query, string map, bool expected)
    {
        // arrange
        var schema = ComposeSchema("type Query @context(name: \"tenant\") { label: String currency(region: Int): String }");
        using var arena = new MemoryArena();
        using var store = CreateStore(schema, arena, arena, query, null, out _);
        var root = new RequirementContextRoot("tenant", SelectionPath.Root, []);
        var read = new FieldSelectionMapParser(map).Parse();

        // act
        var ownsRead = store.SelectsDeferredContext(root, read, default);

        // assert
        Assert.Equal(expected, ownsRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureDeferredContext_Should_UseTheConcreteOwner_When_AnotherBranchSelectsTheSameField(bool snapshot)
    {
        // arrange
        var schema = ComposeSchema("""
            type Query { markets: [Market!]! }
            interface Market @context(name: "tenant") { currency: String product: Product! }
            type Europe implements Market { currency: String product: Product! }
            type Asia implements Market { currency: String product: Product! }
            type Product { id: ID! }
            """);
        using var arena = new MemoryArena();
        using var sources = new MemoryArena();
        using var receiver = CreateStore(schema, arena, sources,
            "{ markets { __typename ... on Europe { currency } product { id } } }",
            """{"data":{"markets":[{"__typename":"Europe","currency":"EUR","product":{"id":"1"}},{"__typename":"Asia","product":{"id":"2"}}]}}""",
            out _);
        using var child = CreateStore(schema, arena, sources, "{ markets { product { id } } }", null, out _);
        var root = new RequirementContextRoot("tenant", SelectionPath.Parse("$.markets"), []);
        var anchor = SelectionPath.Parse("$.markets.product");
        var requirement = new OperationRequirement("currency", new NamedTypeNode("String"), anchor,
            new FieldSelectionMapParser("$tenant.currency").Parse(), [root]);
        var id = new OperationRequirement("id", new NamedTypeNode("ID"), anchor,
            new FieldSelectionMapParser("id").Parse(), []);

        // act
        using (var producer = CreateStore(schema, arena, sources,
            "{ markets { __typename ... on Asia { currency } } }",
            """{"data":{"markets":[{"__typename":"Europe"},{"__typename":"Asia","currency":"JPY"}]}}""",
            out _))
        {
            (snapshot ? child : receiver).CaptureDeferredContext([producer], requirement, root, snapshot, receiver);
        }

        var rows = snapshot
            ? receiver.CreateIncrementalVariableValues(anchor, [requirement, id], child)
            : receiver.CreateVariableValueSets(anchor, [], [requirement, id]);

        // assert
        Assert.Equal(new (string?, string?)[] { ("EUR", "1"), ("JPY", "2") }, rows.Select(row =>
        {
            using var json = JsonDocument.Parse(row.Values.AsSequence());
            return (json.RootElement.GetProperty("currency").GetString(), json.RootElement.GetProperty("id").GetString());
        }));
    }

    [Theory]
    [InlineData("{\"currency\":null}", "null")]
    [InlineData("{}", null)]
    [InlineData("null", null)]
    public void CaptureDeferredContext_Should_NotFallBack_When_NearerOwnerReturnsNullOrOmitsValue(
        string nearContext, string? expected)
    {
        // arrange
        var schema = ComposeSchema("""
            type Query { market: Market }
            type Market @context(name: "tenant") { currency: String product: Product! }
            type Product { id: ID! }
            """);
        using var arena = new MemoryArena();
        using var sources = new MemoryArena();
        using var receiver = CreateStore(schema, arena, sources, "{ market { product { id } } }",
            """{"data":{"market":{"product":{"id":"1"}}}}""", out _);
        var root = new RequirementContextRoot("tenant", SelectionPath.Parse("$.market"), []);
        var anchor = SelectionPath.Parse("$.market.product");
        var requirement = new OperationRequirement("currency", new NamedTypeNode("String"), anchor,
            new FieldSelectionMapParser("$tenant.currency").Parse(), [root]);
        const string producerQuery = "{ market { currency } }";

        // act
        using (var far = CreateStore(schema, arena, sources, producerQuery,
            """{"data":{"market":{"currency":"WRONG"}}}""", out _))
        using (var near = CreateStore(schema, arena, sources, producerQuery,
            $$$"""{"data":{"market":{{{nearContext}}}}}""", out _))
        {
            receiver.CaptureDeferredContext([near, far], requirement, root, forSnapshot: false, receiver);
        }

        var rows = receiver.CreateVariableValueSets(anchor, [], [requirement]);

        // assert
        if (expected is null)
        {
            Assert.Empty(rows);
        }
        else
        {
            using var json = JsonDocument.Parse(Assert.Single(rows).Values.AsSequence());
            Assert.Equal(expected, json.RootElement.GetProperty("currency").GetRawText());
        }
    }

    [Theory]
    [InlineData("EUR", "JPY", false)]
    [InlineData("JPY", "EUR", false)]
    [InlineData("EUR", "JPY", true)]
    [InlineData("JPY", "EUR", true)]
    public void CaptureDeferredContext_Should_KeepCurrenciesByPath_When_ProductKeyRepeats(
        string first, string second, bool snapshot)
    {
        // arrange
        var schema = ComposeSchema("""
            type Query { markets: [Market!]! }
            type Market @context(name: "tenant") { currency: String! product: Product! }
            type Product { id: ID! sku: String! details: String }
            """);
        using var arena = new MemoryArena();
        using var sources = new MemoryArena();
        using var receiver = CreateStore(schema, arena, sources, "{ regions: markets { product { id sku } } }",
            """{"data":{"regions":[{"product":{"id":"1","sku":"one"}},{"product":{"id":"1","sku":"one"}}]}}""",
            out var receiverOperation);
        using var child = CreateStore(schema, arena, sources, "{ regions: markets { product { details } } }",
            null, out var childOperation);
        var context = new RequirementContextRoot("tenant", SelectionPath.Parse("$.regions"), []);
        var anchor = SelectionPath.Parse("$.regions.product");
        OperationRequirement[] requirements =
        [
            new("currency", new NamedTypeNode("String"), anchor, new FieldSelectionMapParser("$tenant.currency").Parse(), [context]),
            new("id", new NamedTypeNode("ID"), anchor, new FieldSelectionMapParser("id").Parse(), []),
            new("sku", new NamedTypeNode("String"), anchor, new FieldSelectionMapParser("sku").Parse(), [])
        ];

        // act
        using (var producer = CreateStore(schema, arena, sources, "{ regions: markets { currency } }",
            $$$"""{"data":{"regions":[{"currency":"{{{first}}}"},{"currency":"{{{second}}}"}]}}""",
            out _))
        {
            (snapshot ? child : receiver).CaptureDeferredContext([producer], requirements[0], context, snapshot, receiver);
        }

        var rows = snapshot
            ? receiver.CreateIncrementalVariableValues(anchor, requirements, child)
            : receiver.CreateVariableValueSets(anchor, [], requirements);

        // assert
        Assert.Equal(2, rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            Assert.Equal(Path.Root.Append("regions").Append(i).Append("product"),
                row.Path.ToPath(snapshot ? childOperation : receiverOperation));
            Assert.True(row.AdditionalPaths.IsDefaultOrEmpty);
            using var json = JsonDocument.Parse(row.Values.AsSequence());
            var value = json.RootElement;
            Assert.Equal((i == 0 ? first : second, "1", "one"),
                (value.GetProperty("currency").GetString(), value.GetProperty("id").GetString(), value.GetProperty("sku").GetString()));
        }
    }

    private FetchResultStore CreateStore(
        FusionSchemaDefinition schema, MemoryArena arena, MemoryArena sources,
        string query, string? payload, out Operation operation)
    {
        var plan = PlanOperation(schema, query);
        operation = plan.Operation;
        var store = new FetchResultStore();
        store.Initialize(arena, schema, DefaultErrorHandler.Default, operation, ErrorHandlingMode.Propagate,
            default, default, 16);
        if (payload is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(payload);
            var document = SourceResultDocument.Parse(sources, bytes, bytes.Length);
            var node = (OperationExecutionNode)plan.RootNodes.Single();
            store.AddPartialResults(SelectionPath.Root, [new SourceSchemaResult(CompactPath.Root, document)],
                node.ResultSelectionSet, false);
        }

        return store;
    }

    private async Task ProbeAsync(
        Snapshot snapshot, bool direct, bool aliasFirst, string currency, bool single,
        bool nonContext = false, bool parsed = false, bool siblingAlias = false, bool checkContextLifetime = false,
        bool objectInput = false)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var schemas = ReducedSchemas(direct, nonContext);
        if (objectInput)
        {
            schemas[^1] = schemas[^1].Replace(
                "currency: String! @require(field: \"$tenant.currency\")",
                "currency: CurrencyInput! @require(field: \"{ code: $tenant.currency }\")",
                StringComparison.Ordinal) + "\ninput CurrencyInput { code: String! }";
        }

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
                                $"{ctx.Parent<string>()}/{ctx.ArgumentValue<string>("sku")}/{(objectInput
                                    ? ((StringValueNode)ctx.ArgumentLiteral<ObjectValueNode>("currency").Fields[0].Value).Value
                                    : direct ? ctx.ArgumentValue<string?>("currency") ?? "null" : "indirect")}"));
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
            var expectedSources = new List<string> { "catalog", "market", "reviews" };
            var expectedCalls = new List<string> { "catalog product=1", "reviews lookup=1", $"outer={outer}" };
            if (!single)
            {
                expectedSources.Add("catalog");
                expectedCalls.Add("catalog product=1");
            }

            if (siblingAlias)
            {
                expectedCalls.Add("catalog product=2");
            }

            if (!nonContext)
            {
                expectedCalls.Add($"market currency={run.Currency}");
            }

            var skuProvider = direct || nonContext ? "plainSku" : "contextualSku";
            for (var i = 0; i < (single ? 1 : 2); i++)
            {
                expectedSources.Add(skuProvider);
                expectedCalls.Add($"{skuProvider} lookup=1");
                expectedCalls.Add($"{skuProvider} sku={sku}");
            }

            if (single && !direct)
            {
                expectedSources.AddRange(["firstKey", "secondKey"]);
                expectedCalls.AddRange(["firstKey lookup=1", "secondKey lookup=K1-1"]);
            }

            if (!run.Omitted)
            {
                expectedCalls.Add($"inner={inner}");
                if (!single)
                {
                    expectedSources.Add("reviews");
                    expectedCalls.Add("reviews lookup=1");
                }
            }

            Assert.Equal(expectedSources.Order(), run.Calls
                .Where(call => call.StartsWith("HTTP ", StringComparison.Ordinal))
                .Select(call => call[5..call.IndexOf(':')]).Order());
            Assert.Equal(expectedCalls.Order(), run.Calls
                .Where(call => !call.StartsWith("HTTP ", StringComparison.Ordinal)).Order());
            Assert.Equal(run.Omitted ? 0 : 1, run.Calls.Count(call => call.StartsWith("HTTP reviews:", StringComparison.Ordinal)
                && call.Contains("details: summary", StringComparison.Ordinal)));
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
