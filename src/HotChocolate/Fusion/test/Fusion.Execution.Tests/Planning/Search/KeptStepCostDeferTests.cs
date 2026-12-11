using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class KeptStepCostDeferTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_ScheduleDeferredKeyProvider_When_ForeignRequirement()
    {
        // arrange
        var schema = ComposeProductSchema();
        const string operation =
            """
            query {
                product(id: "1") {
                    name
                    ... @defer {
                        reviews
                    }
                }
            }
            """;
        var baseline = PlanMeasures.Measure(PlanOperation(schema, operation));

        // act
        var plan = PlanOperation(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var measures = PlanMeasures.Measure(plan);
        Assert.True(measures.Operations <= baseline.Operations && measures.Depth <= baseline.Depth
            && measures.RepeatedLookups <= baseline.RepeatedLookups, $"{measures} vs {baseline}");
        var deferred = Assert.Single(plan.IncrementalPlans);
        var provider = Assert.IsType<OperationExecutionNode>(deferred.RootNodes.Single());
        var lookup = deferred.AllNodes.OfType<OperationExecutionNode>().Single(node => node.SchemaName == "b");
        Assert.Equal("a", provider.SchemaName);
        Assert.Same(provider, lookup.Dependencies.ToArray().Single());
    }

    [Fact]
    public void Plan_Should_ScheduleDeferredKeyProvider_When_NestedSharedRequirement()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            schema {
                query: Query
            }

            type Query {
                product(id: ID!): Product @lookup
            }

            type Product @key(fields: "id") {
                id: ID!
                name: String!
            }
            """,
            """
            # name: b
            schema {
                query: Query
            }

            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                productSku: String!
            }
            """,
            """
            # name: c
            schema {
                query: Query
            }

            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                reviews(productSku: String! @require(field: "productSku")): [String!]!
                summary(productSku: String! @require(field: "productSku")): String!
            }
            """);
        const string operation =
            """
            query {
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
            """;
        var baseline = PlanMeasures.Measure(PlanOperation(schema, operation));

        // act
        var plan = PlanOperation(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var measures = PlanMeasures.Measure(plan);
        Assert.True(measures.Operations <= baseline.Operations && measures.Depth <= baseline.Depth
            && measures.RepeatedLookups <= baseline.RepeatedLookups, $"{measures} vs {baseline}");
        var outer = plan.IncrementalPlans[0];
        var inner = plan.IncrementalPlans[1];
        var outerNodes = outer.AllNodes.OfType<OperationExecutionNode>().ToArray();
        var provider = outerNodes.Single(node => node.SchemaName == "a");
        var lookup = outerNodes.Single(node => node.SchemaName == "b");
        var summary = Assert.IsType<OperationExecutionNode>(Assert.Single(inner.AllNodes));
        Assert.Equal(new[] { provider.Id, lookup.Id }.Order(), summary.ParentDependencies.ToArray().Order());
        Assert.Same(provider, lookup.Dependencies.ToArray().Single());
    }

    [Fact]
    public void Plan_Should_ScheduleDeferredKeyProvider_When_LocalRequirements()
    {
        // arrange
        var schema = ComposeProductSchema();
        const string operation =
            """
            query {
                product(id: "1") {
                    name
                    ... @defer {
                        reviews
                    }
                }
            }
            """;
        var baseline = PlanMeasures.Measure(PlanOperation(schema, operation));

        // act
        var plan = PlanOperation(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var measures = PlanMeasures.Measure(plan);
        Assert.True(measures.Operations <= baseline.Operations && measures.Depth <= baseline.Depth
            && measures.RepeatedLookups <= baseline.RepeatedLookups, $"{measures} vs {baseline}");
        var deferred = Assert.Single(plan.IncrementalPlans);
        var nodes = deferred.AllNodes.OfType<OperationExecutionNode>().ToArray();
        var reviews = nodes.Single(node => node.SchemaName == "c");
        Assert.Empty(deferred.Requirements);
        Assert.Empty(reviews.ParentDependencies.ToArray());
        Assert.Equal(["a", "b"], reviews.Dependencies.ToArray().Cast<OperationExecutionNode>().Select(node => node.SchemaName).Order());
    }

    private static FusionSchemaDefinition ComposeProductSchema()
        => ComposeSchema(
            """
            # name: a
            schema {
                query: Query
            }

            type Query {
                product(id: ID!): Product @lookup
            }

            type Product @key(fields: "id") {
                id: ID!
                name: String!
            }
            """,
            """
            # name: b
            schema {
                query: Query
            }

            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                productSku: String!
            }
            """,
            """
            # name: c
            schema {
                query: Query
            }

            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                reviews(productSku: String! @require(field: "productSku")): [String!]!
            }
            """);
}
