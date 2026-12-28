namespace HotChocolate.Fusion.Planning;

public sealed class NestedTypeFragmentPlanningTests : FusionTestBase
{
    private const string Orders = OrdersBase + "\ntype Order { nr: Int! box: Box }";

    private const string OrdersBase = """
        # name: orders
        type Query {
          orders: [Order!]!
          oCrate(sku: ID!): Crate @lookup @internal
          oBag(sku: ID!): Bag @lookup @internal
          oTin(sku: ID!): Tin @lookup @internal
        }
        interface Box { sku: ID! }
        type Crate implements Box @key(fields: "sku") { sku: ID! }
        type Bag implements Box @key(fields: "sku") { sku: ID! }
        type Tin implements Box @key(fields: "sku") { sku: ID! }
        """;

    private const string Shipping = """
        # name: shipping
        type Query {
          crateBySku(sku: ID!): Crate @lookup
          bagBySku(sku: ID!): Bag @lookup
          tinBySku(sku: ID!): Tin @lookup
        }
        interface Box { sku: ID! label: String }
        interface Heavy { heavyCost: String }
        type Crate implements Box & Heavy @key(fields: "sku") {
          sku: ID!
          label: String
          grade: String
          heavyCost: String
        }
        type Bag implements Box & Heavy @key(fields: "sku") { sku: ID! label: String heavyCost: String }
        type Tin implements Box @key(fields: "sku") { sku: ID! label: String }
        """;

    private const string ShippingByCode = """
        # name: shipping
        type Query {
          crateBySku(sku: ID!): Crate @lookup
          bagBySku(sku: ID!): Bag @lookup
          tinByCode(code: String!): Tin @lookup
        }
        interface Heavy { heavyCost: String }
        type Crate implements Heavy @key(fields: "sku") { sku: ID! heavyCost: String }
        type Bag implements Heavy @key(fields: "sku") { sku: ID! heavyCost: String }
        type Tin implements Heavy @key(fields: "code") { sku: ID! @shareable code: String! heavyCost: String }
        """;

    private const string Codes = """
        # name: codes
        type Query { tinBySku(sku: ID!): Tin @lookup @internal }
        type Tin @key(fields: "sku") { sku: ID! code: String! @shareable }
        """;

    [Fact]
    public void Plan_Should_CombineLookups_When_NestedFragmentMatchesTheExpandedType()
    {
        // arrange
        var schema = ComposeSchema(Orders, Shipping);

        // act
        var plan = PlanOperation(schema, """
            { orders { nr box { sku ... on Heavy { heavyCost ... on Crate { label } } } } }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_CombineLookups_When_OuterFragmentHasACondition()
    {
        // arrange
        var schema = ComposeSchema(Orders, Shipping);

        // act
        var plan = PlanOperation(schema, """
            query($include: Boolean!) {
              orders { nr box { sku ... on Heavy @include(if: $include) { heavyCost ... on Crate { label } } } }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepTypeRefinement_When_ConcreteFragmentEnclosesAnInterfaceFragment()
    {
        // arrange
        var schema = ComposeSchema(Orders, Shipping);

        // act
        var plan = PlanOperation(schema, """
            { orders { nr box { sku ... on Crate { grade ... on Heavy { heavyCost ... on Crate { label } } } } } }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ScopeLookupKey_When_OnlyOneRuntimeTypeHasIt()
    {
        // arrange
        var schema = ComposeSchema(Orders, ShippingByCode, Codes);

        // act
        var plan = PlanOperation(schema, """
            { orders { nr box { sku ... on Heavy { heavyCost } } } }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepLookupKeyUnscoped_When_AllImplementationsReturnTheSameType()
    {
        // arrange
        const string orders = OrdersBase + "\n" + """
            interface Order { nr: Int! box: Box }
            type Special implements Order { nr: Int! box: Tin }
            type Other implements Order { nr: Int! box: Tin }
            """;
        var schema = ComposeSchema(orders, ShippingByCode, Codes);

        // act
        var plan = PlanOperation(schema, """
            { orders { nr box { sku ... on Heavy { heavyCost } } } }
            """);

        // assert
        plan.Operation.Definition.ToString().MatchInlineSnapshot("""
            {
              orders {
                __typename @fusion__requirement
                nr
                box {
                  __typename @fusion__requirement
                  sku
                  ... on Heavy {
                    heavyCost
                    code @fusion__requirement
                    sku @fusion__requirement
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Plan_Should_ScopeLookupKey_When_NestedFieldNeedsASecondLookup()
    {
        // arrange
        var schema = ComposeSchema(
            Orders,
            """
            # name: shipping
            type Query {
              crateBySku(sku: ID!): Crate @lookup
              bagBySku(sku: ID!): Bag @lookup
              tinBySku(sku: ID!): Tin @lookup
            }
            interface Heavy { heavyCost: String }
            type Crate implements Heavy @key(fields: "sku") { sku: ID! heavyCost: String }
            type Bag implements Heavy @key(fields: "sku") { sku: ID! heavyCost: String }
            type Tin implements Heavy @key(fields: "sku") { sku: ID! heavyCost: String code: String! @shareable }
            """,
            """
            # name: labels
            type Query { tinByCode(code: String!): Tin @lookup }
            type Tin @key(fields: "code") { sku: ID! @shareable code: String! tag: String }
            """);

        // act
        var plan = PlanOperation(schema, """
            { orders { nr box { sku ... on Heavy { heavyCost ... on Tin { tag } } } } }
            """);

        // assert
        MatchSnapshot(plan);
    }
}
