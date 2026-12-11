namespace HotChocolate.Fusion.Planning.Search;

[Collection(SerialPlannerSearchCollection.Name)]
public sealed class KeptStepCostTests(ITestOutputHelper output) : FusionTestBase
{
    [Fact]
    public void Plan_Should_NotExceedMainOperations_When_Seed523()
    {
        // arrange
        const string operation = """{ userById(id: "1") { name f0_0 f0_1 friend0 { name f0_0 f1_0 f2_0 f2_1 f3_0 f4_0 } f1_0 f1_1 friend1 { name f0_0 f1_0 f2_0 f2_1 f3_0 f4_0 } f2_0 f2_1 f4_0 } }""";
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              userById(id: ID!): User @lookup
              users: [User]
            }
            type User {
              id: ID!
              name: String
              email: String! @shareable
            }
            """,
            """
            # name: s0
            type Query {
              lkId0(id: ID! @is(field: "id")): User @lookup @internal
              lkEmail0(email: String! @is(field: "email")): User @lookup @internal
            }
            type User {
              id: ID!
              email: String! @shareable
              f0_0: String
              f0_1: String
              friend0: User
            }
            """,
            """
            # name: s1
            type Query {
              lkId1(id: ID! @is(field: "id")): User @lookup @internal
            }
            type User {
              id: ID!
              f1_0: String
              f1_1: String
              friend1: User
            }
            """,
            """
            # name: s2
            type Query {
              lkId2(id: ID! @is(field: "id")): User @lookup @internal
              prod2(id: ID! @is(field: "id")): Product @lookup @internal
            }
            type User {
              id: ID!
              email: String! @shareable
              f2_0: String
              f2_1: String
              p2: Product
            }
            type Product { id: ID! pf2: String }
            """,
            """
            # name: s3
            type Query {
              lkId3(id: ID! @is(field: "id")): User @lookup @internal
            }
            type User {
              id: ID!
              email: String! @shareable
              f3_0: String
              o3: Info3
            }
            type Info3 { x: String y: String }
            """,
            """
            # name: s4
            type Query {
              lkEmail4(email: String! @is(field: "email")): User @lookup @internal
            }
            type User {
              email: String! @shareable
              f4_0: String
            }
            """);

        // act
        var plan = PlanOperation(schema, operation, CreateOptions());
        var measures = PlanMeasures.Measure(plan);

        // assert
        output.WriteLine($"Seed 523: {measures}, {plan.ExpandedNodes} expanded nodes.");
        Assert.InRange(measures.Operations, 1, 12);
        Assert.InRange(measures.Depth, 1, 4);
        Assert.Equal(0, measures.RepeatedLookups);
    }

    [Fact]
    public void Plan_Should_NotExceedMainOperations_When_Seed46()
    {
        // arrange
        const string operation = """{ users { f0_1 p0 { pf0 pf1 pf2 pf3 } f1_0 o1 { x y } p1 { pf0 pf1 pf2 pf3 } o2 { x y } friend2 { f0_1 f1_1 f3_0 f3_1 } p2 { pf0 pf1 pf2 pf3 } f3_1 p3 { pf0 pf1 pf2 pf3 } f4_0 r4 } }""";
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              userById(id: ID!): User @lookup
              users: [User]
            }
            type User {
              id: ID!
              name: String
              email: String! @shareable
            }
            """,
            """
            # name: s0
            type Query {
              lkId0(id: ID! @is(field: "id")): User @lookup @internal
              prod0(id: ID! @is(field: "id")): Product @lookup @internal
            }
            type User {
              id: ID!
              f0_0: String
              f0_1: String
              p0: Product
            }
            type Product { id: ID! pf0: String }
            """,
            """
            # name: s1
            type Query {
              lkId1(id: ID! @is(field: "id")): User @lookup @internal
              lkEmail1(email: String! @is(field: "email")): User @lookup @internal
              prod1(id: ID! @is(field: "id")): Product @lookup @internal
            }
            type User {
              id: ID!
              email: String! @shareable
              f1_0: String
              f1_1: String
              o1: Info1
              p1: Product
            }
            type Info1 { x: String y: String }
            type Product { id: ID! pf1: String }
            """,
            """
            # name: s2
            type Query {
              lkEmail2(email: String! @is(field: "email")): User @lookup @internal
              prod2(id: ID! @is(field: "id")): Product @lookup @internal
            }
            type User {
              email: String! @shareable
              f2_0: String
              o2: Info2
              friend2: User
              p2: Product
            }
            type Info2 { x: String y: String }
            type Product { id: ID! pf2: String }
            """,
            """
            # name: s3
            type Query {
              lkId3(id: ID! @is(field: "id")): User @lookup @internal
              lkEmail3(email: String! @is(field: "email")): User @lookup @internal
              prod3(id: ID! @is(field: "id")): Product @lookup @internal
            }
            type User {
              id: ID!
              email: String! @shareable
              f3_0: String
              f3_1: String
              o3: Info3
              p3: Product
            }
            type Info3 { x: String y: String }
            type Product { id: ID! pf3: String }
            """,
            """
            # name: s4
            type Query {
              lkId4(id: ID! @is(field: "id")): User @lookup @internal
            }
            type User {
              id: ID!
              email: String! @shareable
              f4_0: String
              r4(arg: String @require(field: "name")): String
            }
            """);

        // act
        var plan = PlanOperation(schema, operation, CreateOptions());
        var measures = PlanMeasures.Measure(plan);

        // assert
        output.WriteLine($"Seed 46: {measures}, {plan.ExpandedNodes} expanded nodes.");
        Assert.InRange(measures.Operations, 1, 13);
        Assert.InRange(measures.Depth, 1, 4);
        Assert.Equal(0, measures.RepeatedLookups);
    }

    [Fact]
    public void Plan_Should_NotExceedMainOperations_When_Seed514()
    {
        // arrange
        const string operation = """{ userById(id: "1") { f1_1 r1 o2 { x y } r2 } }""";
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              userById(id: ID!): User @lookup
              users: [User]
            }
            type User {
              id: ID!
              name: String
            }
            """,
            """
            # name: s0
            type Query {
              lkId0(id: ID! @is(field: "id")): User @lookup @internal
              lkEmail0(email: String! @is(field: "email")): User @lookup @internal
            }
            type User {
              id: ID!
              email: String! @shareable
              f0_0: String
              shared: String @shareable
            }
            """,
            """
            # name: s1
            type Query {
              lkEmail1(email: String! @is(field: "email")): User @lookup @internal
            }
            type User {
              email: String! @shareable
              f1_0: String
              f1_1: String
              r1(arg: String @require(field: "name")): String
            }
            """,
            """
            # name: s2
            type Query {
              lkEmail2(email: String! @is(field: "email")): User @lookup @internal
            }
            type User {
              email: String! @shareable
              f2_0: String
              o2: Info2
              r2(arg: String @require(field: "name")): String
            }
            type Info2 { x: String y: String }
            """);

        // act
        var plan = PlanOperation(schema, operation, CreateOptions());
        var measures = PlanMeasures.Measure(plan);

        // assert
        output.WriteLine($"Seed 514: {measures}, {plan.ExpandedNodes} expanded nodes.");
        Assert.InRange(measures.Operations, 1, 4);
        Assert.InRange(measures.Depth, 1, 4);
        Assert.Equal(0, measures.RepeatedLookups);
    }

    internal static OperationPlannerOptions CreateOptions()
        => new()
        {
            UseExactPruneBound = true,
            UseDependencyDepth = true,
            ReduceLookupOrder = true,
            DeduplicateStates = true,
            CostKeptSteps = true,

            MaxExpandedNodes = 2_000_000
        };
}
