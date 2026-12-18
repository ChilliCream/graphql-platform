using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public sealed class NestedDeferDependencyTests : FusionTestBase
{
    private const string Catalog = """
        # name: catalog
        type Query { product(id: ID!): Product @lookup }
        type Product @key(fields: "id") {
            id: ID!
            name: String!
        }
        """;

    private const string Market = """
        # name: market
        type Query @context(name: "tenant") {
            marketName: String!
            currency: String!
        }
        """;

    private const string PlainSku = """
        # name: plainSku
        type Query { productById(id: ID!): Product @lookup @internal }
        type Product @key(fields: "id") {
            id: ID!
            productSku: String! @shareable
        }
        """;

    private const string Reviews = """
        # name: reviews
        type Query @context(name: "tenant") {
            currency: String! @external
            productById(id: ID!): Product @lookup @internal
        }
        type Product @key(fields: "id") {
            id: ID!
            reviews(sku: String! @require(field: "productSku")): [String!]!
            summary(
                sku: String! @require(field: "productSku")
                currency: String! @require(field: "$tenant.currency")
            ): String!
        }
        """;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Plan_Should_KeepOnlyImmediateParentReferences_When_NestedDeferImportsFromTwoScopes(
        bool collision, bool roundtrip)
    {
        // arrange
        var schema = ComposeSchema(collision ? [Catalog, Market, PlainSku, Reviews] : ContextualSchemas());
        const string query = """
            {
                product(id: "1") {
                    name
                    ... @defer(label: "outer") {
                        reviews
                        ... @defer(label: "inner") { details: summary }
                    }
                }
                marketName
            }
            """;

        // act
        var plan = PlanOperation(schema, query);
        if (roundtrip)
        {
            var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
            var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());
            plan = parser.Parse(Encoding.UTF8.GetBytes(new JsonOperationPlanFormatter().Format(plan)));
        }

        // assert
        var outer = plan.IncrementalPlans.Single(part => part.DeliveryGroups.Single().Label == "outer");
        var inner = plan.IncrementalPlans.Single(part => part.DeliveryGroups.Single().Label == "inner");
        var catalog = outer.AllNodes.Single(node => node.SchemaName == "catalog");
        var sku = outer.AllNodes.Single(node => node.SchemaName == (collision ? "plainSku" : "contextualSku"));
        var market = plan.AllNodes.OfType<OperationExecutionNode>().Single(node => node.SchemaName == "market");
        var review = inner.AllNodes.OfType<OperationExecutionNode>().Single();
        var requirements = review.Requirements.ToArray().ToDictionary(item => item.Map.ToString());
        var lookup = Selections(review).Single();
        var summary = lookup.SelectionSet!.Selections.OfType<FieldNode>().Single();
        var currency = requirements["$tenant.currency"];
        var contextRoot = currency.ContextRoots.Single();

        Assert.Equal(new[] { catalog.Id, sku.Id }.Order(), review.ParentDependencies.ToArray().Order());
        Assert.Equal(collision, market.Id == catalog.Id || market.Id == sku.Id);
        Assert.Contains(Selections(market), field => field.Name.Value == "currency");
        Assert.Equal(
            new[] { requirements["id"].Key, requirements["productSku"].Key, currency.Key },
            new[] { Variable(lookup, "id"), Variable(summary, "sku"), Variable(summary, "currency") });
        $"{summary.Alias?.Value}: {summary.Name.Value}\n{currency.Path}\n{contextRoot.Name}: {contextRoot.Path}"
            .MatchInlineSnapshot("""
                details: summary
                $.product
                tenant: $
                """);
    }

    private static IEnumerable<FieldNode> Selections(OperationExecutionNode node)
        => Utf8GraphQLParser.Parse(node.Operation.Value.Span).Definitions
            .OfType<OperationDefinitionNode>().Single().SelectionSet.Selections.OfType<FieldNode>();

    private static string Variable(FieldNode field, string argument)
        => ((VariableNode)field.Arguments.Single(arg => arg.Name.Value == argument).Value).Name.Value;

    private static string[] ContextualSchemas() =>
        [
            Catalog,
            Market,
            """
            # name: firstKey
            type Query { productById(id: ID!): Product @lookup @internal }
            type Product @key(fields: "id") {
                id: ID!
                key1: ID! @shareable
            }
            """,
            """
            # name: secondKey
            type Query { productByKey1(key1: ID!): Product @lookup @internal }
            type Product @key(fields: "key1") {
                key1: ID! @shareable
                key2: ID! @shareable
            }
            """,
            """
            # name: plainSku
            type Query { productByKey2(key2: ID!): Product @lookup @internal }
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
            Reviews
        ];
}
