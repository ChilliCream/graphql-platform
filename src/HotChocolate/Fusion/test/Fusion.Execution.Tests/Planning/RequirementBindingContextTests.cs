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

    [Fact]
    public void Plan_Should_PreserveCoalesceBindings_When_ContextParentsDiffer()
    {
        // arrange
        var schema = CreateSchema(Billing + " ?? " + Shipping);
        var plan = PlanOperation(schema, CollisionQuery);

        // act
        var fresh = Inspect(plan);
        var parsed = Inspect(RoundTrip(schema, plan));

        // assert
        fresh.Map.MatchInlineSnapshot("$userContext.billing.fusion__requirement_currency_0.isoCode"
            + " ?? $userContext.shipping.fusion__requirement_currency_1.isoCode");
        fresh.Bindings.MatchInlineSnapshot("{ billing { fusion__requirement_currency_0: currency(region: \"US\") { isoCode } }"
            + " shipping { fusion__requirement_currency_1: currency(region: \"CA\") { isoCode } } }");
        Assert.Equal(fresh, parsed);

        static (string Map, string Bindings) Inspect(OperationPlan value)
        {
            var requirement = value.AllNodes.OfType<OperationExecutionNode>()
                .SelectMany(node => node.GetRequirementsArray()).Single(r => !r.ContextRoots.IsDefaultOrEmpty);
            return (requirement.Map.ToString(), requirement.ContextReadBindings.Single()!.ToString(false));
        }
    }

    private static FusionSchemaDefinition CreateSchema(string map)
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
                amount(currency: String! @require(field: {{new StringValueNode(map)}})): Int!
            }
            input RouterContext @routerContext { currency: String @fromEnvironmentVariable(name: "CURRENCY") }
            """);

    private static OperationPlan RoundTrip(FusionSchemaDefinition schema, OperationPlan plan)
    {
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());
        return parser.Parse(Encoding.UTF8.GetBytes(new JsonOperationPlanFormatter().Format(plan)));
    }
}
