using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

public sealed class NestedDeferContextTests : FusionTestBase
{
    [Fact]
    public void NestedDefer_Should_DependOnEnclosingContextProvider()
    {
        // arrange
        // The plain SKU provider is reachable through id, key1, and key2.
        var schema = ComposeSchema(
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
            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                reviews(sku: String! @require(field: "productSku")): [String!]!
                summary(sku: String! @require(field: "productSku")): String!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
                marketName
                product(id: "1") {
                    name
                    ... @defer(label: "outer") {
                        reviews
                        ... @defer(label: "inner") {
                            summary
                        }
                    }
                }
            }
            """);

        // assert
        TestContext.Current.TestOutputHelper!.WriteLine(new YamlOperationPlanFormatter().Format(plan));
        var rootNodes = plan.AllNodes.OfType<OperationExecutionNode>().ToArray();
        var market = rootNodes.Single(node => node.SchemaName == "market");
        var catalog = rootNodes.Single(node => node.SchemaName == "catalog");
        var promotedSku = rootNodes.Single(node => node.SchemaName == "contextualSku");
        var marketOperation = Utf8GraphQLParser.Parse(market.Operation.Value.Span)
            .Definitions.OfType<OperationDefinitionNode>().Single();
        var outer = plan.IncrementalPlans.Single(part => part.DeliveryGroups.Single().Label == "outer");
        var inner = plan.IncrementalPlans.Single(part => part.DeliveryGroups.Single().Label == "inner");
        var outerSku = outer.AllNodes.Single(node => node.SchemaName == "contextualSku");
        var innerSummary = inner.AllNodes.Single(node => node.SchemaName == "reviews");

        Assert.Contains(marketOperation.SelectionSet.Selections,
            selection => selection is FieldNode { Name.Value: "currency" });
        Assert.Contains(promotedSku.Dependencies.ToArray(), node => ReferenceEquals(node, catalog));
        Assert.Same(outerSku, innerSummary.ParentDependencies.ToArray()
            .Select(outer.GetNodeById).Single(node => node.SchemaName == "contextualSku"));
        Assert.True(promotedSku.Dependencies.ToArray().Any(node => ReferenceEquals(node, market)),
            "The promoted contextual SKU lookup must depend on the root market currency fetch.");
    }
}
