using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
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
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, true)]
    public Task ExecuteAsync_Should_SendBothContextNames_When_TheyShareAnAncestor(
        bool parsed, bool single, bool reversed, bool distinct)
        => ProbeAsync(Snapshot.Create(), direct: true, aliasFirst: false, "EUR", single,
            parsed: parsed, objectInput: true, twoNames: true, reversed: reversed, distinct: distinct);

    [Theory]
    [InlineData(false, false, "$tenant.money.{ code: code }", false)]
    [InlineData(true, false, "$tenant.money.{ code: code }", false)]
    [InlineData(false, false, "$tenant.money[code]", true)]
    [InlineData(true, false, "$tenant.money[code]", true)]
    [InlineData(false, false, "{ code: $tenant.money.code | $tenant.money.fallback }", false)]
    [InlineData(true, false, "{ code: $tenant.money.code | $tenant.money.fallback }", false)]
    [InlineData(false, false, "{ code: $tenant.money.code }", false)]
    [InlineData(true, false, "{ code: $tenant.money.code }", false)]
    [InlineData(false, true, "$tenant.money.{ code: code }", false)]
    [InlineData(true, true, "$tenant.money.{ code: code }", false)]
    [InlineData(false, true, "$tenant.money[code]", true)]
    [InlineData(true, true, "$tenant.money[code]", true)]
    [InlineData(false, true, "{ code: $tenant.money.code | $tenant.money.fallback }", false)]
    [InlineData(true, true, "{ code: $tenant.money.code | $tenant.money.fallback }", false)]
    public Task ExecuteAsync_Should_DeliverDetails_When_InnerProjectionNeedsAncestorContext(
        bool parsed, bool single, string map, bool list)
        => ProbeAsync(Snapshot.Create(), direct: true, aliasFirst: false, "EUR", single,
            parsed: parsed, projection: map, listProjection: list);

    [Theory]
    [InlineData("query($include: Boolean!) { label currency @include(if: $include) }", "$tenant.currency", false)]
    [InlineData("{ label currency }", "$tenant.currency", true)]
    [InlineData("{ label currency(region: 2) }", "$tenant.currency(region: 1)", false)]
    [InlineData("{ label currency(region: 1) }", "$tenant.currency(region: 1)", true)]
    [InlineData("{ label other: currency }", "$tenant.currency", false)]
    [InlineData("{ currency: label }", "$tenant.currency", false)]
    [InlineData("{ money { code } }", "$tenant.money.{ code }", true)]
    [InlineData("{ code money { other: code } }", "$tenant.money.{ code }", false)]
    [InlineData("query($include: Boolean!) { money { label code @include(if: $include) } }",
        "$tenant.money.{ code }", false)]
    [InlineData("{ money { code(region: 2) } }", "$tenant.money.{ code: code(region: 1) }", false)]
    [InlineData("{ monies { code(region: 1) } }", "$tenant.monies[code(region: 1)]", true)]
    [InlineData("{ monies { code(region: 2) } }", "$tenant.monies[code(region: 1)]", false)]
    [InlineData("{ money { code fallback } }", "{ code: $tenant.money.code | $tenant.money.fallback }", true)]
    [InlineData("{ money { code other: fallback } }", "{ code: $tenant.money.code | $tenant.money.fallback }", false)]
    public void CaptureDeferredContext_Should_ForwardValue_When_SelectionIsActiveAndMatches(
        string query, string map, bool expected)
    {
        // arrange
        var schema = ComposeSchema("""
            type Query @context(name: "tenant") {
                label: String currency(region: Int): String code: String money: Money monies: [Money]
                product: Product test(input: CurrencyInput): String
            }
            type Money { label: String code(region: Int): String fallback: String }
            type Product { id: ID! }
            input CurrencyInput { code: String fallback: String }
            """);
        using var arena = new MemoryArena();
        using var sources = new MemoryArena();
        using var receiver = CreateStore(schema, arena, sources, "{ product { id } }",
            """{"data":{"product":{"id":"1"}}}""", out _);
        using var producer = CreateStore(schema, arena, sources, query,
            "{\"data\":{\"label\":\"L\",\"currency\":\"EUR\",\"other\":\"EUR\","
            + "\"money\":{\"label\":\"L\",\"code\":\"EUR\",\"fallback\":\"USD\",\"other\":\"USD\"},"
            + "\"monies\":[{\"code\":\"EUR\"}]}}", out _);
        var anchor = SelectionPath.Parse("$.product");
        ITypeNode type = map.Contains('[')
            ? new ListTypeNode(new NamedTypeNode("String"))
            : map.Contains('{') ? new NamedTypeNode("CurrencyInput") : new NamedTypeNode("String");
        var requirement = new OperationRequirement("value", type, anchor,
            new FieldSelectionMapParser(map).Parse(), [new("tenant", SelectionPath.Root, [])]);

        // act
        receiver.CaptureDeferredContext([producer], requirement, forSnapshot: false, receiver);
        var rows = receiver.CreateVariableValueSets(anchor, [], [requirement]);

        // assert
        Assert.Equal(expected ? 1 : 0, rows.Length);

        if (query is "{ label other: currency }" or "{ code money { other: code } }")
        {
            var isCurrency = map == "$tenant.currency";
            using var goodProducer = CreateStore(schema, arena, sources,
                isCurrency ? "{ currency }" : "{ money { code } }",
                isCurrency ? """{"data":{"currency":"EUR"}}""" : """{"data":{"money":{"code":"EUR"}}}""",
                out _);
            receiver.CaptureDeferredContext([goodProducer], requirement, forSnapshot: false, receiver);
            var fallbackRows = receiver.CreateVariableValueSets(anchor, [], [requirement]);

            Assert.Single(fallbackRows);
            using var json = JsonDocument.Parse(fallbackRows[0].Values.AsSequence());
            Assert.Equal(isCurrency ? "\"EUR\"" : "{\"code\":\"EUR\"}",
                json.RootElement.GetProperty("value").GetRawText());
        }
    }

    [Theory]
    [InlineData("$tenant.money.{ code }", true)]
    [InlineData("$tenant.money[code]", true)]
    [InlineData("{ code: $tenant.money.code | $tenant.money.fallback }", true)]
    [InlineData("{ code: $tenant.money.code | code }", false)]
    [InlineData("{ code: $tenant.money.code | $other.money.code }", false)]
    [InlineData("{ code: $tenant.money.code, fallback }", false)]
    public void CaptureDeferredContext_Should_ForwardValue_When_AllReadsUseTheBoundContext(string map, bool expected)
    {
        // arrange
        var list = map.Contains('[');
        var schema = ComposeSchema($$"""
            type Query @context(name: "tenant") {
                money: {{(list ? "[Money]" : "Money")}} code: String fallback: String
                product: Product test(input: CurrencyInput): String
            }
            type Money { code: String fallback: String }
            type Product { id: ID! }
            input CurrencyInput { code: String fallback: String }
            """);
        using var arena = new MemoryArena();
        using var sources = new MemoryArena();
        using var receiver = CreateStore(schema, arena, sources, "{ product { id } }",
            """{"data":{"product":{"id":"1"}}}""", out _);
        using var producer = CreateStore(schema, arena, sources, "{ code fallback money { code fallback } }",
            list
                ? """{"data":{"code":"EUR","fallback":"USD","money":[{"code":"EUR","fallback":"USD"}]}}"""
                : """{"data":{"code":"EUR","fallback":"USD","money":{"code":"EUR","fallback":"USD"}}}""", out _);
        var anchor = SelectionPath.Parse("$.product");
        ITypeNode type = map.Contains('[')
            ? new ListTypeNode(new NamedTypeNode("String"))
            : new NamedTypeNode("CurrencyInput");
        var requirement = new OperationRequirement("value", type, anchor,
            new FieldSelectionMapParser(map).Parse(), [new("tenant", SelectionPath.Root, [])]);

        // act
        receiver.CaptureDeferredContext([producer], requirement, forSnapshot: false, receiver);
        var rows = receiver.CreateVariableValueSets(anchor, [], [requirement]);

        // assert
        Assert.Equal(expected ? 1 : 0, rows.Length);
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
            (snapshot ? child : receiver).CaptureDeferredContext([producer], requirement, snapshot, receiver);
        }

        var rows = snapshot
            ? receiver.CreateIncrementalVariableValues(anchor, [requirement, id], child)
            : receiver.CreateVariableValueSets(anchor, [], [requirement, id]);

        // assert
        Assert.Equal(new (string?, string?)[] { ("EUR", "1"), ("JPY", "2") }, rows.Select(row =>
        {
            using var json = JsonDocument.Parse(row.Values.AsSequence());
            return (json.RootElement.GetProperty("currency").GetString(),
                json.RootElement.GetProperty("id").GetString());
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
            receiver.CaptureDeferredContext([near, far], requirement, forSnapshot: false, receiver);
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
            new("currency", new NamedTypeNode("String"), anchor,
                new FieldSelectionMapParser("$tenant.currency").Parse(), [context]),
            new("id", new NamedTypeNode("ID"), anchor, new FieldSelectionMapParser("id").Parse(), []),
            new("sku", new NamedTypeNode("String"), anchor, new FieldSelectionMapParser("sku").Parse(), [])
        ];

        // act
        using (var producer = CreateStore(schema, arena, sources, "{ regions: markets { currency } }",
            $$$"""{"data":{"regions":[{"currency":"{{{first}}}"},{"currency":"{{{second}}}"}]}}""",
            out _))
        {
            (snapshot ? child : receiver).CaptureDeferredContext([producer], requirements[0], snapshot, receiver);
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
                (value.GetProperty("currency").GetString(), value.GetProperty("id").GetString(),
                    value.GetProperty("sku").GetString()));
        }
    }

    [Theory]
    [InlineData("$.market", null, "other", true)]
    [InlineData("$", null, "other", false)]
    [InlineData("$.market", "Market", "other", false)]
    [InlineData("$.market", null, "Other", false)]
    [InlineData("$.market", null, "tenant", false)]
    public void CaptureDeferredContext_Should_BindOnlyUnrestrictedNamesAtOnePath(
        string otherPath, string? type, string name, bool expected)
    {
        // arrange
        var schema = ComposeSchema("""
            type Query @context(name: "other") { market: Market currency: String }
            type Market @context(name: "tenant") @context(name: "other") { currency: String product: Product! }
            type Product { id: ID! }
            """);
        using var arena = new MemoryArena();
        using var sources = new MemoryArena();
        using var receiver = CreateStore(schema, arena, sources, "{ market { product { id } } }",
            """{"data":{"market":{"product":{"id":"1"}}}}""", out _);
        using var producer = CreateStore(schema, arena, sources, "{ currency market { currency } }",
            """{"data":{"currency":"WRONG","market":{"currency":"EUR"}}}""", out _);
        var anchor = SelectionPath.Parse("$.market.product");
        var requirement = new OperationRequirement("currency", new NamedTypeNode("String"), anchor,
            new FieldSelectionMapParser("{ code: $tenant.currency, copy: $other.currency }").Parse(),
            [new("tenant", SelectionPath.Parse("$.market"), []), new(name, SelectionPath.Parse(otherPath),
                type is null ? [] : [type])]);

        // act
        receiver.CaptureDeferredContext([producer], requirement, forSnapshot: false, receiver);
        var rows = receiver.CreateVariableValueSets(anchor, [], [requirement]);

        // assert
        Assert.Equal(expected ? 1 : 0, rows.Length);
    }

    public static TheoryData<bool, bool, string, string, string?, string?> DeferredContextOwnershipCases()
    {
        var cases = new TheoryData<bool, bool, string, string, string?, string?>();
        foreach (var twoNames in new[] { false, true })
        {
            foreach (var forSnapshot in new[] { false, true })
            {
                cases.Add(twoNames, forSnapshot, "{ market { currency otherCurrency } }",
                    """{"currency":null,"otherCurrency":"JPY"}""", null, "JPY");
                cases.Add(twoNames, forSnapshot, "{ market { currency otherCurrency } }",
                    """{"otherCurrency":"JPY"}""", null, null);
                cases.Add(twoNames, forSnapshot, "{ market { currency } }", "{}", null, null);
                cases.Add(twoNames, forSnapshot, "{ market { currency } }", """{"currency":null}""", null, null);
                cases.Add(twoNames, forSnapshot, "{ market { currency } }", "null", null, null);
                cases.Add(twoNames, forSnapshot, "{ market { currency } }", """{"currency":"WRONG"}""", null, null);
                cases.Add(twoNames, forSnapshot, "query($on: Boolean!) { market { label currency @include(if: $on) } }",
                    """{"label":"near"}""", "EUR", "USD");
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(DeferredContextOwnershipCases))]
    public void CaptureDeferredContext_Should_NotAssembleATupleAcrossStores(
        bool twoNames, bool forSnapshot, string nearQuery, string nearContext, string? code, string? copy)
    {
        // arrange
        var schema = ComposeSchema("""
            type Query { market: Market }
            type Market @context(name: "tenant") @context(name: "other") {
                label: String currency: String otherCurrency: String product: Product!
            }
            type Product { id: ID! }
            input CurrencyInput { code: String! copy: String! }
            """);
        using var arena = new MemoryArena();
        using var sources = new MemoryArena();
        using var receiver = CreateStore(schema, arena, sources, "{ market { product { id } } }",
            """{"data":{"market":{"product":{"id":"1"}}}}""", out _);
        using var far = CreateStore(schema, arena, sources, "{ market { currency otherCurrency } }",
            """{"data":{"market":{"currency":"EUR","otherCurrency":"USD"}}}""", out _);
        using var near = CreateStore(schema, arena, sources, nearQuery,
            $$$"""{"data":{"market":{{{nearContext}}}}}""", out _);
        var path = SelectionPath.Parse("$.market");
        var anchor = SelectionPath.Parse("$.market.product");
        var requirement = new OperationRequirement("currency", new NamedTypeNode("CurrencyInput"), anchor,
            new FieldSelectionMapParser(twoNames
                ? "{ code: $tenant.currency, copy: $other.otherCurrency }"
                : "{ code: $tenant.currency, copy: $tenant.otherCurrency }").Parse(),
            twoNames ? [new("tenant", path, []), new("other", path, [])] : [new("tenant", path, [])]);
        using var child = forSnapshot
            ? CreateStore(schema, arena, sources, "{ market { product { id } } }", null, out _)
            : null;

        // act
        var target = child ?? receiver;
        target.CaptureDeferredContext([near, far], requirement, forSnapshot, receiver);
        var rows = child is null
            ? receiver.CreateVariableValueSets(anchor, [], [requirement])
            : receiver.CreateIncrementalVariableValues(anchor, [requirement], child);

        // assert
        if (copy is not null)
        {
            using var json = JsonDocument.Parse(Assert.Single(rows).Values.AsSequence());
            var input = json.RootElement.GetProperty("currency");
            Assert.Equal((code, copy), (input.GetProperty("code").GetString(), input.GetProperty("copy").GetString()));
        }
        else
        {
            Assert.Empty(rows);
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
        bool objectInput = false, string? projection = null, bool listProjection = false,
        bool twoNames = false, bool reversed = false, bool distinct = false)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var schemas = ReducedSchemas(direct, nonContext);
        var hasChoice = projection?.Contains('|') is true;
        if (projection is not null)
        {
            var moneyType = listProjection ? "[Money!]!" : "Money!";
            var argumentType = listProjection ? "[String!]!" : "CurrencyInput!";
            var fallback = hasChoice ? " fallback: String!" : "";
            var externalFallback = hasChoice ? " fallback: String! @external" : "";
            schemas[1] = schemas[1].Replace("currency: String!", $"money: {moneyType}", StringComparison.Ordinal)
                + $"\ntype Money {{ code: String!{fallback} }}";
            schemas[^1] = schemas[^1].Replace("currency: String! @external", $"money: {moneyType} @external",
                StringComparison.Ordinal)
                + $"\ntype Money {{ code: String! @external{externalFallback} }}";
            schemas[^1] = schemas[^1].Replace(
                "currency: String! @require(field: \"$tenant.currency\")",
                $"currency: {argumentType} @require(field: \"{projection}\")",
                StringComparison.Ordinal);
            if (!listProjection)
            {
                schemas[^1] += "\ninput CurrencyInput { code: String! }";
            }
        }
        else if (objectInput)
        {
            schemas[^1] = schemas[^1].Replace(
                "currency: String! @require(field: \"$tenant.currency\")",
                "currency: CurrencyInput! @require(field: \"{ code: $tenant.currency }\")",
                StringComparison.Ordinal) + "\ninput CurrencyInput { code: String! }";
        }

        if (twoNames)
        {
            var otherField = distinct ? "otherCurrency" : "currency";
            var code = reversed ? $"$other.{otherField}" : "$tenant.currency";
            var copy = reversed ? "$tenant.currency" : $"$other.{otherField}";
            schemas[1] = schemas[1].Replace("@context(name: \"tenant\")",
                "@context(name: \"tenant\") @context(name: \"other\")", StringComparison.Ordinal);
            schemas[^1] = schemas[^1].Replace("@context(name: \"tenant\")",
                "@context(name: \"tenant\") @context(name: \"other\")", StringComparison.Ordinal)
                .Replace("{ code: $tenant.currency }", $"{{ code: {code}, copy: {copy} }}", StringComparison.Ordinal)
                .Replace("code: String! }", "code: String! copy: String }", StringComparison.Ordinal);
            if (distinct)
            {
                schemas[1] = schemas[1].Replace("currency: String!", "currency: String! otherCurrency: String!",
                    StringComparison.Ordinal);
                schemas[^1] = schemas[^1].Replace("currency: String! @external",
                    "currency: String! @external otherCurrency: String! @external", StringComparison.Ordinal);
            }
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
                        builder.AddResolver("Query", "product", ctx => Record("catalog product",
                            ctx.ArgumentValue<string>("id")))
                            .AddResolver("Product", "id", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "name", ctx => $"Product-{ctx.Parent<string>()}");
                        break;
                    case "market":
                        builder.AddResolver("Query", "marketName", _ => "Market");
                        AddCurrencyResolvers(builder, "market", () => marketCurrency, "OTHER");
                        break;
                    case "firstKey":
                        builder.AddResolver("Query", "productById", ctx => Record("firstKey lookup",
                            ctx.ArgumentValue<string>("id")))
                            .AddResolver("Product", "id", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "key1", ctx => $"K1-{ctx.Parent<string>()}");
                        break;
                    case "secondKey":
                        builder.AddResolver("Query", "productByKey1", ctx => Record("secondKey lookup",
                            ctx.ArgumentValue<string>("key1")))
                            .AddResolver("Product", "key1", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "key2", ctx => $"K2-{ctx.Parent<string>()}");
                        break;
                    case "plainSku":
                        var useId = direct || nonContext;
                        builder.AddResolver("Query", useId ? "productById" : "productByKey2",
                                ctx => Record("plainSku lookup", ctx.ArgumentValue<string>(useId ? "id" : "key2")))
                            .AddResolver("Product", useId ? "id" : "key2", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "productSku", ctx => Record("plainSku sku",
                                $"SKU-{ctx.Parent<string>()}"));
                        break;
                    case "contextualSku":
                        builder.AddResolver("Query", "currency",
                            _ => Record("unexpected contextualSku currency", "WRONG"))
                            .AddResolver("Query", "productById", ctx => Record("contextualSku lookup",
                                ctx.ArgumentValue<string>("id")))
                            .AddResolver("Product", "id", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "productSku", ctx => Record("contextualSku sku",
                                $"SKU-{ctx.ArgumentValue<string>("currency")}-{ctx.Parent<string>()}"));
                        break;
                    case "reviews":
                        AddCurrencyResolvers(builder, "unexpected reviews", () => "WRONG", "WRONG");
                        builder.AddResolver("Query", "productById", ctx => Record("reviews lookup",
                            ctx.ArgumentValue<string>("id")))
                            .AddResolver("Product", "id", ctx => ctx.Parent<string>())
                            .AddResolver("Product", "reviews", ctx => new[] { Record("outer",
                                $"{ctx.Parent<string>()}/{ctx.ArgumentValue<string>("sku")}") })
                            .AddResolver("Product", "summary", ctx => Record("inner",
                                $"{ctx.Parent<string>()}/{ctx.ArgumentValue<string>("sku")}/{(listProjection
                                    ? string.Join(",", ctx.ArgumentValue<string[]>("currency"))
                                    : objectInput || projection is not null
                                        ? ((StringValueNode)ctx.ArgumentLiteral<ObjectValueNode>("currency")
                                            .Fields.Single(field => field.Name.Value == "code").Value).Value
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
            query = query.Replace("... @defer(label: \"inner\") { details: summary }", "details: summary",
                StringComparison.Ordinal);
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
            if (reversed && distinct)
            {
                inner = $"{outer}/JPY";
            }

            var data = siblingAlias
                ? aliasFirst
                    ? "\"marketName\":\"Market\",\"other\":{\"name\":\"Product-2\"},\"product\":{\"name\":\"Product-1\"}"
                    : "\"product\":{\"name\":\"Product-1\"},\"other\":{\"name\":\"Product-2\"},\"marketName\":\"Market\""
                : "\"product\":{\"name\":\"Product-1\"},\"marketName\":\"Market\"";
            var initial =
                $$$"""{"data":{ {{{data}}} },"pending":[{"id":"0","path":["product"],"label":"outer"}],"hasNext":true}""";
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
                if (hasChoice)
                {
                    expectedCalls.Add("market fallback=OTHER");
                }
            }

            if (distinct)
            {
                expectedCalls.Add("market other currency=JPY");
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
            var detailCalls = run.Calls.Where(call => call.StartsWith("HTTP reviews:", StringComparison.Ordinal)
                && call.Contains("details: summary", StringComparison.Ordinal)).ToArray();
            Assert.Equal(run.Omitted ? 0 : 1, detailCalls.Length);
            if (twoNames)
            {
                using var http = JsonDocument.Parse(detailCalls[0]["HTTP reviews: ".Length..]);
                var variables = http.RootElement.GetProperty("variables").EnumerateObject().ToArray();
                var input = variables.Single(variable => variable.Name.EndsWith("_currency",
                    StringComparison.Ordinal)).Value;
                var values = variables.Where(variable => !variable.Name.EndsWith("_currency", StringComparison.Ordinal))
                    .OrderBy(variable => variable.Name.Split('_')[^1], StringComparer.Ordinal)
                    .Select(variable => variable.Value.GetString());
                var other = distinct ? "JPY" : run.Currency;
                string?[] expectedVariables = single
                    ? ["1", sku, sku, reversed ? other : run.Currency, reversed ? run.Currency : other]
                    : ["1", sku, reversed ? other : run.Currency, reversed ? run.Currency : other];
                Assert.Equal(expectedVariables,
                    values.Concat([input.GetProperty("code").GetString(), input.GetProperty("copy").GetString()]));
            }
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

        void AddCurrencyResolvers(IRequestExecutorBuilder builder, string source, Func<string?> getCurrency,
            string fallback)
        {
            if (projection is null)
            {
                builder.AddResolver("Query", "currency", _ => Record($"{source} currency", getCurrency()));
                if (distinct)
                {
                    builder.AddResolver("Query", "otherCurrency", _ => Record($"{source} other currency",
                        source == "market" ? "JPY" : "WRONG"));
                }

                return;
            }

            builder.AddResolver("Query", "money", _ => listProjection ? new[] { source } : source)
                .AddResolver("Money", "code", _ => Record($"{source} currency", getCurrency()));
            if (hasChoice)
            {
                builder.AddResolver("Money", "fallback", _ => Record($"{source} fallback", fallback));
            }
        }

        string? Record(string argument, string? value)
        {
            calls.Enqueue($"{argument}={value}");
            return value;
        }
    }

    private sealed class CaptureRequests(string schema, ConcurrentQueue<string> calls,
        Func<bool> omitCurrency) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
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
