using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class CyclicStepDependencyPlanningTests : FusionTestBase
{
    private const int RequirementOrders = 32;
    private static readonly TimeSpan s_planningLimit = TimeSpan.FromSeconds(5);

    [Fact]
    public void CreatePlan_Should_EndBeforeLimit_When_StepsDependOnEachOtherInACycle()
    {
        // arrange
        var schema = CreateItemSchema();
        var shiftsAtLimit = new List<int>();

        // act
        // A variable named __fusion_<n>_v reserves the requirement number n, so each shift plans the
        // operation with another set of requirement numbers.
        for (var shift = 0; shift < RequirementOrders; shift++)
        {
            using var cts = new CancellationTokenSource(s_planningLimit);

            try
            {
                PlanOperation(schema, CreateMutation(shift), cts.Token);
            }
            catch (InvalidOperationException)
            {
                // Planning ended with its own error. The error is not subject of this test.
            }
            catch (OperationCanceledException)
            {
                shiftsAtLimit.Add(shift);
            }
        }

        // assert
        Assert.Empty(shiftsAtLimit);
    }

    private static string CreateMutation(int reservedRequirements)
    {
        var variables = reservedRequirements == 0
            ? string.Empty
            : "("
                + string.Join(
                    " ",
                    Enumerable.Range(1, reservedRequirements).Select(i => $"$__fusion_{i}_v: String"))
                + ")";

        return $$"""
            mutation {{variables}} {
              createItem(id: "1") {
                id
                ... @defer {
                  ... { x: seal }
                  y: tax
                }
              }
            }
            """;
    }

    private static FusionSchemaDefinition CreateItemSchema()
        => ComposeSchema(
            """
            # name: b
            type Query { itemById(id: ID!): Item @lookup @internal }
            type Item @key(fields: "id") @key(fields: "sku") {
                id: ID!
                sku: String!
                ownerName: String
            }
            """,
            """
            # name: c
            type Query { items: [Item!]! itemById(id: ID!): Item @lookup @internal }
            type Mutation { createItem(id: ID!): Item! }
            type Item @key(fields: "id") {
                id: ID!
                label(name: String @require(field: "ownerName")): String!
                seal(banner: String @require(field: "banner")): String!
            }
            """,
            """
            # name: d
            type Query { itemById(id: ID!): Item @lookup @internal }
            type Item @key(fields: "id") { id: ID! rating: String }
            """,
            """
            # name: e
            type Query { itemById(id: ID!): Item @lookup @internal }
            type Item @key(fields: "id") {
                id: ID!
                banner(label: String @require(field: "label")): String!
                tax(price: String @require(field: "price")): String!
            }
            """,
            """
            # name: h
            type Query { itemBySku(sku: String!): Item @lookup @internal }
            type Item @key(fields: "sku") { sku: String! price: String }
            """);
}
