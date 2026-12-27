using System.Text;
using System.Text.Json.Nodes;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class OperationPlannerOrdinalOrderTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_OrderNodeBranchesByOrdinal_When_TypeNamesSortDifferentlyByCulture()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              node(id: ID!): Node @lookup
            }

            interface Node {
              id: ID!
            }

            type Digital implements Node {
              id: ID!
              size: Int!
            }

            type DVD implements Node {
              id: ID!
              title: String!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              node(id: "1") {
                ... on Digital { size }
                ... on DVD { title }
              }
            }
            """);

        // assert
        var json = JsonNode.Parse(new JsonOperationPlanFormatter().Format(plan))!;
        var node = json["nodes"]!.AsArray().Single(t => (string?)t!["type"] == "Node")!;
        var branches = node["branches"]!.AsObject().Select(t => $"{t.Key}:{(int)t.Value!}");
        Assert.Equal(["DVD:4", "Digital:3"], branches);
    }

    [Fact]
    public void Plan_Should_OrderRequirementsByOrdinal_When_NamesDifferInCaseAndUnderscore()
    {
        // arrange
        var schema = CreateSchemaWithCompositeKey();

        // act
        var plan = PlanOperation(schema, "{ books { title } }");

        // assert
        var lookup = plan.AllNodes
            .OfType<OperationExecutionNode>()
            .Single(t => t.SchemaName == "b");
        Assert.Equal(
            ["__fusion_1_ID", "__fusion_1_aB", "__fusion_1_a_b", "__fusion_1_id"],
            lookup.Requirements.ToArray().Select(t => t.Key));
    }

    [Fact]
    public void Plan_Should_OrderVariableDefinitionsByOrdinal_When_NamesDifferInCaseAndUnderscore()
    {
        // arrange
        var schema = CreateSchemaWithCompositeKey();

        // act
        var plan = PlanOperation(schema, "{ books { title } }");

        // assert
        var lookup = plan.AllNodes
            .OfType<OperationExecutionNode>()
            .Single(t => t.SchemaName == "b");
        Assert.Equal(
            "query Op_123456789101112_2("
            + "$__fusion_1_ID: ID!, $__fusion_1_aB: String!, $__fusion_1_a_b: String!, $__fusion_1_id: ID!"
            + ") { bookByKey(a_b: $__fusion_1_a_b, aB: $__fusion_1_aB, id: $__fusion_1_id, ID: $__fusion_1_ID)"
            + " { title } }",
            Encoding.UTF8.GetString(lookup.Operation.Value.Span));
    }

    private static FusionSchemaDefinition CreateSchemaWithCompositeKey()
    {
        return ComposeSchema(
            """
            # name: a
            type Query {
              books: [Book!]!
            }

            type Book @key(fields: "a_b aB id ID") {
              a_b: String!
              aB: String!
              id: ID!
              ID: ID!
            }
            """,
            """
            # name: b
            type Query {
              bookByKey(a_b: String!, aB: String!, id: ID!, ID: ID!): Book @lookup @internal
            }

            type Book @key(fields: "a_b aB id ID") {
              a_b: String!
              aB: String!
              id: ID!
              ID: ID!
              title: String!
            }
            """);
    }
}
