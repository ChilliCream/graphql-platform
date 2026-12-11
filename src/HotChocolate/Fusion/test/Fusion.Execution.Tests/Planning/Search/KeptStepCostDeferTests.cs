using HotChocolate.Language;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class KeptStepCostDeferTests : FusionTestBase
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Plan_Should_FetchDeferredKeyAtItsResponsePath_When_AnAliasedSiblingUsesTheSameField(bool aliasFirst)
    {
        // arrange
        var schema = ComposeProductSchema();
        const string sibling = "other: product(id: \"2\") { name }";
        const string anchor = "product(id: \"1\") { name ... @defer { reviews } }";
        var operation = aliasFirst ? $"{{ {sibling} {anchor} }}" : $"{{ {anchor} {sibling} }}";

        // act
        var plan = PlanOperation(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var provider = (OperationExecutionNode)plan.AllNodes.Single();
        var lookup = plan.IncrementalPlans.Single().AllNodes.OfType<OperationExecutionNode>()
            .Single(node => node.SchemaName == "b");
        var fields = Utf8GraphQLParser.Parse(provider.Operation.Value.Span).Definitions
            .OfType<OperationDefinitionNode>().Single().SelectionSet.Selections.Cast<FieldNode>()
            .ToDictionary(field => (field.Alias ?? field.Name).Value);
        Assert.Equal("a", provider.SchemaName);
        Assert.Equal(provider.Id, lookup.ParentDependencies.ToArray().Single());
        Assert.Equal("$.product", lookup.Requirements.ToArray().Single().Path.ToString());
        Assert.Equal(["id", "name"], fields["product"].SelectionSet!.Selections.Cast<FieldNode>()
            .Select(field => field.Name.Value).Order(StringComparer.Ordinal));
        Assert.Equal(["name"], fields["other"].SelectionSet!.Selections.Cast<FieldNode>()
            .Select(field => field.Name.Value));
    }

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
        var defaultPlan = PlanOperation(schema, operation);
        var baseline = PlanMeasures.Measure(defaultPlan);

        // act
        var plan = PlanOperation(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var measures = PlanMeasures.Measure(plan);
        var deferred = Assert.Single(plan.IncrementalPlans);
        var provider = Assert.IsType<OperationExecutionNode>(plan.AllNodes.Single());
        var lookup = Assert.IsType<OperationExecutionNode>(deferred.RootNodes.Single());
        Assert.Equal(("a", "b", provider.Id), (provider.SchemaName, lookup.SchemaName, lookup.ParentDependencies.ToArray().Single()));
        AssertMeasures(baseline, measures, new PlanMeasures(3, 3, 0));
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
        var defaultPlan = PlanOperation(schema, operation);
        var baseline = PlanMeasures.Measure(defaultPlan);

        // act
        var plan = PlanOperation(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var measures = PlanMeasures.Measure(plan);
        var outer = plan.IncrementalPlans[0];
        var inner = plan.IncrementalPlans[1];
        var outerNodes = outer.AllNodes.OfType<OperationExecutionNode>().ToArray();
        var provider = Assert.IsType<OperationExecutionNode>(plan.AllNodes.Single());
        var lookup = outerNodes.Single(node => node.SchemaName == "b");
        var summary = Assert.IsType<OperationExecutionNode>(inner.AllNodes.Single());
        Assert.Equal(lookup.Id, summary.ParentDependencies.ToArray().Single());
        Assert.Equal(provider.Id, lookup.ParentDependencies.ToArray().Single());
        AssertMeasures(baseline, measures, new PlanMeasures(4, 3, 1));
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
        var defaultPlan = PlanOperation(schema, operation);
        var baseline = PlanMeasures.Measure(defaultPlan);

        // act
        var plan = PlanOperation(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var measures = PlanMeasures.Measure(plan);
        var deferred = Assert.Single(plan.IncrementalPlans);
        var nodes = deferred.AllNodes.OfType<OperationExecutionNode>().ToArray();
        var reviews = nodes.Single(node => node.SchemaName == "c");
        Assert.Empty(reviews.ParentDependencies.ToArray());
        Assert.Same(nodes.Single(node => node.SchemaName == "b"), reviews.Dependencies.ToArray().Single());
        var provider = plan.AllNodes.Cast<OperationExecutionNode>().Single();
        Assert.Equal(("a", provider.Id), (provider.SchemaName,
            nodes.Single(node => node.SchemaName == "b").ParentDependencies.ToArray().Single()));
        AssertMeasures(baseline, measures, new PlanMeasures(3, 3, 0));
    }

    private static void AssertMeasures(PlanMeasures baseline, PlanMeasures actual, PlanMeasures expected)
    {
        Assert.Equal(expected, actual);
        Assert.Equal(3, baseline.Depth);
        Assert.True(actual.Operations <= baseline.Operations && actual.Depth <= baseline.Depth
            && actual.RepeatedLookups <= baseline.RepeatedLookups, $"{actual} vs {baseline}");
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
