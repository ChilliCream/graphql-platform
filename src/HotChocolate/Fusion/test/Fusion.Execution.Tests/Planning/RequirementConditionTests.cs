using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementConditionTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_LoadRequirementPerCondition_When_FieldIsSelectedTwiceWithDifferentConditions()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementPerCondition_When_FieldsOfTwoSchemasShareTheRequirement()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: tag @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_CarryConditionThroughRequirementChain_When_LastFieldOfChainIsConditional()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: seal @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_CarryConditionThroughRequirementChain_When_FirstFieldOfChainIsConditional()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: seal @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementUnconditionally_When_RequirementChainIsSharedWithConditionalField()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: seal
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_SplitLookupsOfOneSchema_When_EveryPlanOfTheFirstSearchIsCyclic()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                x: banner
                y: seal
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ConditionEveryLookup_When_FieldsOfRequirementChainShareCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: banner @include(if: $a)
                y: seal @include(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_SearchOnce_When_FirstSearchFindsPlan()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                x: banner
              }
            }
            """);

        // assert
        Assert.Equal(9, plan.ExpandedNodes);
    }

    [Fact]
    public void Plan_Should_NotDelayRequirementChain_When_ConditionalFieldMatchesKeyLookup()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: seal @include(if: $a)
                y: tax @include(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_InlineFieldIntoKeyLookup_When_NoFieldIsConditional()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                x: seal
                y: tax
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepIdenticalLookupsApart_When_MergeWouldMakePlanDeeper()
    {
        // arrange
        var schema = CreateOrderSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              orders {
                id
                fee @include(if: $a)
                shipping @include(if: $a)
                buyer {
                  id
                  discount @include(if: $a)
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_MergeIdenticalConditionalLookups_When_PlanDoesNotGetDeeper()
    {
        // arrange
        var schema = CreateOrderSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              orders {
                id
                fee @include(if: $a)
                bprice @include(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementUnderReaderCondition_When_ClientFieldHasFurtherCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementPerCondition_When_ReadersHaveDifferentConditions()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
                z: banner @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementUnderReaderCondition_When_ClientFieldsHaveOtherConditions()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
                z: sku @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_FieldWithRequirementIsInlinedWithoutCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: note @include(if: $a)
                y: rank
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_OperationHasDeferredFragment()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
                ... @defer {
                  z: ownerName
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchItemsOnce_When_FieldIsSelectedTwiceNextToDeferredFragment()
    {
        // arrange
        var schema = CreateMediaSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                i: id
                ... @skip(if: $a) {
                  w: ownerStamp
                }
                x: coverLabel
                ... @skip(if: $b) {
                  w: ownerStamp
                }
                ... @defer {
                  title
                }
                price
              }
            }
            """);

        // assert
        // root operations of one source schema can be grouped into a batch node
        var targets = plan.AllNodes.SelectMany<ExecutionNode, SelectionPath>(
            node => node switch
            {
                OperationExecutionNode operation => [operation.Target],
                OperationBatchExecutionNode batch
                    => batch.Operations.ToArray().OfType<SingleOperationDefinition>().Select(t => t.Target),
                _ => []
            });
        Assert.Equal(1, targets.Count(target => target.IsRoot));
    }

    [Fact]
    public void Plan_Should_LoadRequirementPerCondition_When_ProtectedFieldReadsItWithoutCondition()
    {
        // arrange
        var schema = CreatePolicySchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
                z: closed
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementUnderReaderCondition_When_ProtectedFieldSharesCondition()
    {
        // arrange
        var schema = CreatePolicySchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                z: closed @skip(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementPerCondition_When_ContextRequirementReadsItWithoutCondition()
    {
        // arrange
        var schema = CreateContextSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              me {
                id
                name @skip(if: $a) @include(if: $b)
                discount @include(if: $b)
                orders {
                  id
                  amount
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_NodeFieldReadsIt()
    {
        // arrange
        var schema = CreateNodeSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              node(id: "1") {
                ... on Item {
                  x: stock @skip(if: $a) @include(if: $b)
                  y: label @include(if: $b)
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepUnconditionalRequirement_When_DeferredFieldsHaveDifferentConditions()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                ... @defer {
                  x: banner @include(if: $a)
                  y: tag
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_EqualPlanOfPlainFragment_When_DeferIsDisabled()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var disabledDefer = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                ... @defer(if: false) {
                  y: tag
                }
              }
            }
            """);
        var plainFragment = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                ... {
                  y: tag
                }
              }
            }
            """);

        // assert
        var formatter = new YamlOperationPlanFormatter();
        Assert.Equal(formatter.Format(plainFragment), formatter.Format(disabledDefer));
    }

    [Fact]
    public void Plan_Should_KeepConditionOfLookup_When_RequirementLookupNeedsKey()
    {
        // arrange
        var schema = CreateRatingSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                x: seal @include(if: $a)
                y: rating @include(if: $b)
                z: banner
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotRequestFieldThroughItsOwnKey_When_FieldIsConditional()
    {
        // arrange
        var schema = CreateVendorSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: grade
                y: banner
                z: sku @include(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotRequestFieldThroughItsOwnKey_When_NestedItemIsConditional()
    {
        // arrange
        var schema = CreateVendorSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!, $c: Boolean!) {
              items {
                id
                x: twin @include(if: $c) {
                  id
                  x: ownerName @include(if: $a)
                  y: tag @skip(if: $b)
                }
                y: sku @include(if: $b)
                z: label
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadLookupKeyFromParentStep_When_RequiringFieldIsConditional()
    {
        // arrange
        var schema = CreateVendorSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!, $c: Boolean!) {
              items {
                x: tag
                y: ownerName @include(if: $b)
                z: tag @include(if: $c) @skip(if: $a)
                u: grade @skip(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotBranchOnKeySourceOfEveryRequirement_When_ReadersHaveDifferentConditions()
    {
        // arrange
        var schema = CreateVendorSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!, $c: Boolean!) {
              items {
                x: twin @skip(if: $c) {
                  x: tax @include(if: $a)
                  y: sku @include(if: $b)
                }
                ... @skip(if: $c) @include(if: $c) {
                  ... @skip(if: $a) {
                    y: grade @include(if: $c)
                  }
                  m: title
                }
                ...F @include(if: $b)
                z: tag @include(if: $b)
                u: vendor {
                  id
                  name @include(if: $c)
                }
                u: vendor @skip(if: $c) @include(if: $b) {
                  name
                }
                ...F @include(if: $c) @skip(if: $c)
              }
            }

            fragment F on Item {
              p: stock @include(if: $c)
              q: both
            }
            """);

        // assert
        Assert.Equal(241, plan.ExpandedNodes);
    }

    [Fact]
    public void Plan_Should_FetchFieldInStepOfItsOwn_When_ConditionalFieldAddsRequirement()
    {
        // arrange
        var schema = CreateOrderSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($c: Boolean!) {
              orders {
                id
                shipping
                buyer {
                  id
                }
                bshipping @skip(if: $c)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadFieldFromOtherSchema_When_LookupRequiresTheField()
    {
        // arrange
        var schema = CreateVendorSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items @include(if: $a) {
                id
                x: price @include(if: $b)
                y: tag
                z: tax
              }
              items @include(if: $a) {
                j: sku
                k: rating
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_CarryConditionOfReader_When_FragmentIsSpreadUnderTwoConditions()
    {
        // arrange
        var schema = CreateVendorSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                ...F @include(if: $a)
                ...F @include(if: $b)
              }
            }

            fragment F on Item {
              x: vendor {
                id
                name
              }
              y: label
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    private static FusionSchemaDefinition CreateSchema()
        => ComposeSchema(
            """
            # name: b
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              ownerName: String
              stock: String
              sku: String! @shareable
            }
            """,
            """
            # name: c
            type Query {
              items: [Item!]!
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              title: String
              label(name: String @require(field: "ownerName")): String!
              seal(banner: String @require(field: "banner")): String!
            }
            """,
            """
            # name: e
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              tag(name: String @require(field: "ownerName")): String!
              note: String
              rank(title: String @require(field: "title")): String
              banner(label: String @require(field: "label")): String!
              tax(price: String @require(field: "price")): String!
            }
            """,
            """
            # name: h
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              price: String
            }
            """);

    private static FusionSchemaDefinition CreateRatingSchema()
        => ComposeSchema(
            """
            # name: b
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              ownerName: String
            }
            """,
            """
            # name: c
            type Query {
              items: [Item!]!
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              label(name: String @require(field: "ownerName")): String!
              seal(banner: String @require(field: "banner")): String!
            }
            """,
            """
            # name: d
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              rating: String
            }
            """,
            """
            # name: e
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              banner(label: String @require(field: "label")): String!
            }
            """);

    private static FusionSchemaDefinition CreateVendorSchema()
        => ComposeSchema(
            """
            # name: b
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              ownerName: String
              stock: String
              sku: String! @shareable
            }
            """,
            """
            # name: c
            type Query {
              items: [Item!]!
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              title: String
              twin: Item
              label(name: String @require(field: "ownerName")): String!
              vendor(name: String @require(field: "ownerName")): Vendor
              grade(rating: String @require(field: "rating")): String!
              both(
                name: String @require(field: "ownerName")
                rating: String @require(field: "rating")): String!
            }

            type Vendor @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: d
            type Query {
              itemById(id: String!): Item @lookup @internal
              vendorById(id: String!): Vendor @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              rating: String
            }

            type Vendor @key(fields: "id") {
              id: String!
              name: String
            }
            """,
            """
            # name: e
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              tag(name: String @require(field: "ownerName")): String!
              banner(label: String @require(field: "label")): String!
              tax(price: String @require(field: "price")): String!
            }
            """,
            """
            # name: h
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              price: String
            }
            """);

    private static FusionSchemaDefinition CreateOrderSchema()
        => ComposeSchema(
            """
            # name: a
            type Query {
              orderById(id: String!): Order @lookup @internal
              customerById(id: String!): Customer @lookup @internal
              addressById(id: String!): Address @lookup @internal
            }

            type Order @key(fields: "id") {
              id: String!
              shipping(zone: Int @require(field: "customer.address.zone")): Int
              price(discount: Int @require(field: "customer.discount")): Int
              bprice(discount: Int @require(field: "buyer.discount")): Int
              bshipping(zone: Int @require(field: "buyer.address.zone")): Int
            }

            type Customer @key(fields: "id") {
              id: String!
              discount: Int
            }

            type Address @key(fields: "id") {
              id: String!
              zone: Int
            }
            """,
            """
            # name: b
            type Query {
              orders: [Order!]!
              customerById(id: String!): Customer @lookup @internal
            }

            type Order @key(fields: "id") {
              id: String!
              customer: Customer
            }

            type Customer @key(fields: "id") {
              id: String!
              address: Address @shareable
            }

            type Address @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: d
            type Query {
              orderById(id: String!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: String!
              buyer: Customer
            }

            type Customer @key(fields: "id") {
              id: String!
              address: Address @shareable
            }

            type Address @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: e
            type Query {
              orderById(id: String!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: String!
              fee(discount: Int @require(field: "customer.discount")): Int
              bfee(discount: Int @require(field: "buyer.discount")): Int
            }
            """);

    private static FusionSchemaDefinition CreateMediaSchema()
        => ComposeSchema(
            """
            # name: b
            type Query {
              itemById(id: String!): Item @lookup @internal
              photoById(id: String!): Photo @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              price: Int
            }

            type Photo @key(fields: "id") {
              id: String!
              owner: Owner
            }

            type Owner @key(fields: "id") {
              id: String!
              name: String @shareable
            }
            """,
            """
            # name: c
            type Query {
              items: [Item]!
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              title: String! @shareable
              media: Media
              cover: Cover!
            }

            interface Media {
              id: String!
              owner: Owner
            }

            type Photo implements Media @key(fields: "id") {
              id: String!
              owner: Owner @external
            }

            type Video implements Media {
              id: String!
              owner: Owner
            }

            type Owner @key(fields: "id") {
              id: String!
              name: String @shareable
            }

            type Cover @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: d
            type Query {
              coverById(id: String!): Cover @lookup @internal
            }

            type Cover @key(fields: "id") {
              id: String!
              artist: Owner
            }

            type Owner @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: e
            type Query {
              ownerById(id: String!): Owner @lookup @internal
            }

            type Owner @key(fields: "id") {
              id: String!
              name: String @shareable
            }
            """,
            """
            # name: r
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              title: String! @shareable
              ownerStamp(name: String @require(field: "media.owner.name")): String!
              coverLabel(name: String @require(field: "cover.artist.name")): String
            }
            """);

    private static FusionSchemaDefinition CreatePolicySchema()
        => ComposeSchema(
            """
            # name: b
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              ownerName: String
              stock: String
              secret: String @authenticated
            }

            directive @authenticated on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR
            """,
            """
            # name: c
            type Query {
              items: [Item!]!
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              label(name: String @require(field: "ownerName")): String!
              hidden(name: String @require(field: "ownerName")): String @authenticated
            }

            directive @authenticated on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR
            """,
            """
            # name: e
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              tag(name: String @require(field: "ownerName")): String!
              closed(name: String @require(field: "ownerName")): String @authenticated
            }

            directive @authenticated on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR
            """);

    private static FusionSchemaDefinition CreateContextSchema()
        => ComposeSchema(
            """
            # name: a
            type Query {
              me: User
              orderById(id: ID!): Order @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              orders: [Order!]!
            }

            type Order @key(fields: "id") {
              id: ID!
            }
            """,
            """
            # name: b
            type Query {
              userById(id: ID!): User @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              name: String
              currency: String
              tier: String
            }
            """,
            """
            # name: c
            type Query {
              orderById(id: ID!): Order @lookup @internal
              userById(id: ID!): User @lookup @internal
            }

            type User @key(fields: "id") @context(name: "user") {
              id: ID!
              discount(tier: String @require(field: "tier")): Int
            }

            type Order @key(fields: "id") {
              id: ID!
              amount(currency: String @require(field: "$user.currency")): Int
            }
            """);

    private static FusionSchemaDefinition CreateNodeSchema()
        => ComposeSchema(
            """
            # name: b
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            type Item implements Node @key(fields: "id") {
              id: ID!
              ownerName: String
              stock: String
            }
            """,
            """
            # name: c
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            type Item implements Node @key(fields: "id") {
              id: ID!
              title: String
              label(name: String @require(field: "ownerName")): String
            }
            """);
}
