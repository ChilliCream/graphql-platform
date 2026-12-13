using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementBindingContextTests : FusionTestBase
{
    private const string Billing = "$userContext.billing.currency(region: \"US\").isoCode";
    private const string Shipping = "$userContext.shipping.currency(region: \"CA\").isoCode";
    private const string CollisionQuery = "{ me { billing { currency(region: \"EU\") { isoCode } } shipping { currency(region: \"EU\") { isoCode } } transactions { amount } } }";

    [Theory]
    [InlineData(Billing, "billing", "US", "USD", true)]
    [InlineData(Shipping, "shipping", "CA", "CAD", true)]
    [InlineData(Billing, "billing", "US", "USD", false)]
    public void Plan_Should_ProjectCurrency_When_ContextReadIsNested(string map, string parent, string region, string expected, bool collision)
    {
        // arrange
        var schema = CreateSchema(map);
        var plan = PlanOperation(schema, collision ? CollisionQuery : "{ me { transactions { amount } } }");

        // act
        var fresh = Project(plan);
        var parsed = Project(RoundTrip(schema, plan));

        // assert
        Assert.Equal((expected, collision), fresh);
        Assert.Equal(fresh, parsed);

        (string? Value, bool Aliased) Project(OperationPlan value)
        {
            var producer = value.RootNodes.OfType<OperationExecutionNode>().Single();
            var consumer = value.AllNodes.OfType<OperationExecutionNode>().Single(node => node != producer);
            var requirements = consumer.GetRequirementsArray();
            var requirement = requirements.Single(r => !r.ContextRoots.IsDefaultOrEmpty);
            var fetched = Utf8GraphQLParser.Parse(producer.Operation.Value.Span).Definitions
                .OfType<OperationDefinitionNode>().Single().SelectionSet.Selections.OfType<FieldNode>().Single()
                .SelectionSet!.Selections.OfType<FieldNode>().Single(f => f.Name.Value == parent)
                .SelectionSet!.Selections.OfType<FieldNode>().Single(f => f.Name.Value == "currency"
                    && f.Arguments.Single().Value is StringValueNode argument && argument.Value == region);
            var key = fetched.Alias?.Value ?? fetched.Name.Value;

            using var resultArena = new MemoryArena();
            using var sourceArena = new MemoryArena();
            using var store = new FetchResultStore();
            store.Initialize(resultArena, schema, DefaultErrorHandler.Default, value.Operation,
                ErrorHandlingMode.Propagate, includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
            var client = collision ? "\"currency\":{\"isoCode\":\"EUR\"}," : "";
            var payload = Encoding.UTF8.GetBytes($$$$"""
                {"data":{"me":{"{{{{parent}}}}":{ {{{{client}}}} "{{{{key}}}}":{"isoCode":"{{{{expected}}}}"}},"transactions":[{"id":"t1"}]}}}
                """);
            var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
            Assert.True(store.AddPartialResults(SelectionPath.Root,
                [new SourceSchemaResult(CompactPath.Root, document)], producer.ResultSelectionSet, containsErrors: false));
            var values = store.CreateVariableValueSets(consumer.Target, [], requirements.AsSpan()).Single();
            using var variables = JsonDocument.Parse(values.Values.AsSequence());
            return (variables.RootElement.GetProperty(requirement.Key).GetString(), fetched.Alias is not null);
        }
    }

    [Theory]
    [InlineData("shipping")]
    [InlineData("billing")]
    public void Plan_Should_PreserveCoalesceBindings_When_ContextReadsCollide(string secondParent)
    {
        // arrange
        var schema = CreateSchema(Billing + " ?? " + Shipping.Replace("shipping", secondParent, StringComparison.Ordinal));
        var plan = PlanOperation(schema, CollisionQuery);

        // act
        var fresh = Inspect(plan);
        var parsed = Inspect(RoundTrip(schema, plan));

        // assert
        fresh.Map.MatchInlineSnapshot("$userContext.billing.fusion__requirement_currency_0.isoCode"
            + $" ?? $userContext.{secondParent}.fusion__requirement_currency_1.isoCode");
        const string us = "fusion__requirement_currency_0: currency(region: \"US\") { isoCode }";
        const string ca = "fusion__requirement_currency_1: currency(region: \"CA\") { isoCode }";
        fresh.Bindings.MatchInlineSnapshot(secondParent == "billing"
            ? $"{{ billing {{ {us} {ca} }} }}"
            : $"{{ billing {{ {us} }} shipping {{ {ca} }} }}");
        Assert.Equal(fresh, parsed);

        static (string Map, string Bindings) Inspect(OperationPlan value)
        {
            var requirement = value.AllNodes.OfType<OperationExecutionNode>()
                .SelectMany(node => node.GetRequirementsArray()).Single(r => !r.ContextRoots.IsDefaultOrEmpty);
            return (requirement.Map.ToString(), requirement.ContextReadBindings.Single()!.ToString(false));
        }
    }

    [Fact]
    public void Plan_Should_ProjectBothCurrencies_When_ContextParentsShareAFieldName()
    {
        // arrange
        var schema = CreateSchema($"{{ billing: {Billing} shipping: {Shipping} }}", "Currencies!");
        var plan = PlanOperation(schema, CollisionQuery);

        // act
        var fresh = Project(plan);
        var parsed = Project(RoundTrip(schema, plan));

        // assert
        fresh.MatchInlineSnapshot("""{"billing":"USD","shipping":"CAD"}""");
        Assert.Equal(fresh, parsed);

        string Project(OperationPlan value)
        {
            var producer = value.RootNodes.OfType<OperationExecutionNode>().Single();
            var consumer = value.AllNodes.OfType<OperationExecutionNode>().Single(node => node != producer);
            var requirements = consumer.GetRequirementsArray();
            var requirement = requirements.Single(r => !r.ContextRoots.IsDefaultOrEmpty);
            using var resultArena = new MemoryArena();
            using var sourceArena = new MemoryArena();
            using var store = new FetchResultStore();
            store.Initialize(resultArena, schema, DefaultErrorHandler.Default, value.Operation,
                ErrorHandlingMode.Propagate, includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
            var payload = """
                {"data":{"me":{"billing":{"currency":{"isoCode":"EUR"},"fusion__requirement_currency_0":{"isoCode":"USD"}},
                "shipping":{"currency":{"isoCode":"EUR"},"fusion__requirement_currency_1":{"isoCode":"CAD"}},"transactions":[{"id":"t1"}]}}}
                """u8.ToArray();
            var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
            Assert.True(store.AddPartialResults(SelectionPath.Root,
                [new SourceSchemaResult(CompactPath.Root, document)], producer.ResultSelectionSet, containsErrors: false));
            var values = store.CreateVariableValueSets(consumer.Target, [], requirements.AsSpan()).Single();
            using var variables = JsonDocument.Parse(values.Values.AsSequence());
            return JsonSerializer.Serialize(variables.RootElement.GetProperty(requirement.Key));
        }
    }

    [Theory]
    [InlineData("{ me { id display transactions { amount } } }", new string[0])]
    [InlineData("{ me { id display } other: me { transactions { amount } } }", new[] { "me" })]
    public void Plan_Should_OnlyGateExclusiveReads_When_ContextAlsoRequiresTheField(string query, string[] gated)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { me: User transactionById(id: ID!): Transaction @lookup @internal }
            type User @context(name: "userContext") { id: ID! @shareable currency: String! transactions: [Transaction!]! }
            type Transaction { id: ID! amount(currency: String! @require(field: "$userContext.currency")): Int! }
            """,
            """
            # name: b
            directive @authenticated on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR
            type Query { userById(id: ID!): User @lookup @internal }
            type User { id: ID! @shareable display(currency: String! @require(field: "currency")): String @authenticated }
            """);
        var plan = PlanOperation(schema, query);

        // act
        var fresh = Inspect(plan);
        var parsed = Inspect(RoundTrip(schema, plan));

        // assert
        Assert.Equal(gated, fresh);
        Assert.Equal(fresh, parsed);

        static string[] Inspect(OperationPlan value)
            => value.RootNodes.OfType<OperationExecutionNode>()
                .SelectMany(producer => Utf8GraphQLParser.Parse(producer.Operation.Value.Span).Definitions
                    .OfType<OperationDefinitionNode>().Single().SelectionSet.Selections.OfType<FieldNode>())
                .Where(root => root.SelectionSet?.Selections.OfType<FieldNode>()
                    .Any(field => field.Name.Value == "currency" && field.Directives.Any(d => d.Name.Value == "skip")) == true)
                .Select(root => root.Alias?.Value ?? root.Name.Value)
                .ToArray();
    }

    private static FusionSchemaDefinition CreateSchema(string map, string type = "String!")
        => ComposeSchema($$"""
            type Query { me: User transactionById(id: ID!): Transaction @lookup @internal }
            type User @context(name: "userContext") {
                billing: Preferences!
                shipping: Preferences!
                transactions: [Transaction!]!
            }
            type Preferences { currency(region: String): Currency! }
            type Currency { isoCode: String! }
            type Transaction @key(fields: "id") {
                id: ID!
                amount(currency: {{type}} @require(field: {{new StringValueNode(map)}})): Int!
            }
            input Currencies { billing: String! shipping: String! }
            input RouterContext @routerContext { currency: String @fromEnvironmentVariable(name: "CURRENCY") }
            """);

    private static OperationPlan RoundTrip(FusionSchemaDefinition schema, OperationPlan plan)
    {
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());
        return parser.Parse(Encoding.UTF8.GetBytes(new JsonOperationPlanFormatter().Format(plan)));
    }
}
