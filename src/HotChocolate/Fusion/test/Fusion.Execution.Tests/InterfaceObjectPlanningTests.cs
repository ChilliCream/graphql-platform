using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Types;
using HotChocolate.Types;

namespace HotChocolate.Fusion;

public sealed class InterfaceObjectPlanningTests : FusionTestBase
{
    // Source schema A defines the Media interface and its implementing types; source schema B is an
    // @interfaceObject stand-in contributing "views". A value produced by B is opaque, so the
    // concrete __typename and the implementing-type fields are recovered through the covering
    // interface lookup on A.
    private const string SchemaA =
        """
        # name: a
        type Query {
          mediaById(id: ID!): Media @lookup
          allMedia: [Media!]!
        }
        interface Media {
          id: ID!
          title: String!
        }
        type Book implements Media @key(fields: "id") {
          id: ID!
          title: String!
          isbn: String!
        }
        type Movie implements Media @key(fields: "id") {
          id: ID!
          title: String!
          runtime: Int!
        }
        """;

    private const string SchemaB =
        """
        # name: b
        type Query {
          trendingMedia: [Media!]!
          mediaByKey(id: ID!): Media @lookup @internal
          container: Container
        }
        type Container @key(fields: "id") {
          id: ID!
          media: Media!
        }
        type Media @interfaceObject @key(fields: "id") {
          id: ID!
          views: Int!
        }
        """;

    private const string NonResolvableSchemaA =
        """
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.6", import: ["@key"])

        type Query {
          a: Node
        }

        interface Node @key(fields: "id") {
          id: ID!
        }
        """;

    private const string NonResolvableSchemaB =
        """
        extend schema
          @link(
            url: "https://specs.apollo.dev/federation/v2.6"
            import: ["@key", "@interfaceObject"])

        type Query {
          b: Node
        }

        type Node @key(fields: "id", resolvable: false) @interfaceObject {
          id: ID!
          field: String
        }
        """;

    private const string ResolvableSchemaB =
        """
        extend schema
          @link(
            url: "https://specs.apollo.dev/federation/v2.6"
            import: ["@key", "@interfaceObject"])

        type Node @key(fields: "id") @interfaceObject {
          id: ID!
          field: String
        }
        """;

    private const string HiddenImplementorCatalogSchema =
        """
        # name: catalog
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@inaccessible"])

        interface Item @key(fields: "id") {
          id: ID!
          common: String
        }

        type Visible implements Item @key(fields: "id") {
          id: ID!
          common: String
        }

        type Private implements Item @key(fields: "id") @inaccessible {
          id: ID!
          common: String
        }

        type Query {
          items: [Item]
          alive: String
        }
        """;

    private const string HiddenImplementorExtraSchema =
        """
        # name: extra
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@interfaceObject"])

        type Item @key(fields: "id") @interfaceObject {
          id: ID!
          extra: String
        }

        type Query {
          extraItems: [Item]
        }
        """;

    private const string SingleHiddenImplementorAccountsSchema =
        """
        # name: accounts
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@inaccessible"])

        interface Account @key(fields: "id") {
          id: ID!
          name: String
        }

        type Personal implements Account @key(fields: "id") {
          id: ID!
          name: String
        }

        type Internal implements Account @key(fields: "id") @inaccessible {
          id: ID!
          name: String
        }
        """;

    private const string SingleHiddenImplementorLedgerSchema =
        """
        # name: ledger
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@interfaceObject"])

        type Query {
          rows: [Row]
        }

        type Row {
          account: Account
        }

        type Account @key(fields: "id") @interfaceObject {
          id: ID!
          balance: Int
        }
        """;

    private const string OpaqueProductSchema =
        """
        # name: opaque
        type Query {
          product: Product
        }
        type Product @interfaceObject @key(fields: "id") {
          id: ID!
        }
        """;

    private const string ProductLookupSchema =
        """
        # name: products
        type Query {
          productById(id: ID!): Product @lookup
          breadById(id: ID!): Bread @lookup @internal
        }
        interface Product {
          id: ID!
        }
        type Bread implements Product {
          id: ID!
        }
        """;

    private const string ItemSchemaA =
        """
        # name: a
        type Query {
          itemById(id: ID!): Item @lookup @internal
        }
        interface Item @key(fields: "id") {
          id: ID!
          stock: String
        }
        type Car implements Item @key(fields: "id") {
          id: ID!
          stock: String
        }
        type Bike implements Item @key(fields: "id") {
          id: ID!
          stock: String
        }
        """;

    private const string ItemSchemaB =
        """
        # name: b
        type Query {
          items: [Item!]!
          itemById(id: ID!): Item @lookup @internal
        }
        type Item @interfaceObject @key(fields: "id") {
          id: ID!
          title: String!
          twins: [Item!]!
        }
        """;

    private const string ItemSchemaC =
        """
        # name: c
        type Query {
          itemById(id: ID!): Item @lookup @internal
        }
        type Item @interfaceObject @key(fields: "id") {
          id: ID!
          rating: String
        }
        """;

    private const string ItemPartsSchemaB =
        """
        # name: b
        type Query {
          items: [Item!]!
          itemById(id: ID!): Item @lookup @internal
        }
        type Item @interfaceObject @key(fields: "id") {
          id: ID!
          parts: [Part!]!
        }
        type Part {
          id: ID!
          name: String
          owner: Owner
        }
        type Owner {
          id: ID!
        }
        """;

    private const string ProvidedItemSchemaB =
        """
        # name: b
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.5", import: ["@key", "@external", "@provides", "@interfaceObject", "@shareable"])
        type Query {
          items: [Item!]! @provides(fields: "bits { label }")
        }
        type Item @interfaceObject @key(fields: "id") {
          id: ID!
          bits: [Bit!]!
        }
        type Bit @key(fields: "id", resolvable: false) {
          id: ID!
          name: String
          label: String @external
        }
        """;

    private const string ProvidedItemSchemaC =
        """
        # name: c
        type Query {
          bitById(id: ID!): Bit @lookup @internal
        }
        type Bit @key(fields: "id") {
          id: ID!
          label: String
        }
        """;

    [Fact]
    public void Plan_Should_Route_Fragment_Narrowing_To_Covering_Lookup()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              trendingMedia {
                __typename
                id
                views
                ... on Book { isbn }
                ... on Movie { runtime }
              }
            }
            """);

        // assert
        // The stand-in schema B resolves only the interface-level fields it owns; the concrete
        // __typename and the implementing-type fields are recovered through A's covering interface
        // lookup, keyed by the id available from B.
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Route_TypeName_To_Covering_Lookup()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              trendingMedia {
                __typename
                id
                views
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Compile_Should_ExposeOpaqueInterfaceSelectionSetThroughPublicContracts()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);
        const string sourceText =
            """
            query {
              trendingMedia {
                __typename
                id
                views
                ... on Book { isbn }
              }
            }
            """;
        var plan = PlanOperation(schema, sourceText);
        var standInNode = Assert.Single(
            plan.AllNodes.OfType<OperationExecutionNode>(),
            node => node.ResultSelectionSet
                .TryGetChild("trendingMedia")?.ProducesOpaqueElements is true);
        Assert.Equal("b", standInNode.SchemaName);

        var operation = plan.Operation;
        Assert.Equal(1, operation.RootSelectionSet.Selections.Length);
        var trendingMedia = operation.RootSelectionSet.Selections[0];
        var internalSelectionSet = operation.GetSelectionSet(
            trendingMedia,
            trendingMedia.Type.NamedType<IComplexTypeDefinition>());
        Assert.IsType<FusionInterfaceTypeDefinition>(internalSelectionSet.Type);

        // act and assert
        ISelectionSet selectionSet = internalSelectionSet;
        Assert.Equal("Media", selectionSet.Type.Name);

        var selection = Assert.Single(
            selectionSet.GetSelections(),
            selection => selection.Field.Name == "id");
        Assert.Equal("Media", selection.DeclaringSelectionSet.Type.Name);
    }

    [Fact]
    public void Plan_Should_Skip_Covering_Lookup_When_Only_InterfaceFields_Selected()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              trendingMedia {
                id
              }
            }
            """);

        // assert
        // The client selects neither __typename nor any type-conditioned field, so identity is
        // never observed. The stand-in schema B resolves the interface-level fields on its own and
        // no covering interface lookup is planned (single fetch, Apollo parity).
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Route_ConcreteFragment_TypeNameOnly_To_Covering_Lookup()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              trendingMedia {
                ... on Book { __typename }
              }
            }
            """);

        // assert
        // A concrete fragment whose only selection is __typename still observes identity, so the
        // covering interface lookup on A recovers the concrete type even though nothing else is
        // selected inside the fragment.
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Route_ConcreteFragment_StandInField_Through_StandIn()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              trendingMedia {
                ... on Book { views }
              }
            }
            """);

        // assert
        // "views" is contributed by the stand-in schema B. Under a concrete fragment the covering
        // lookup on A recovers identity, and the projected field is still routed back to B through
        // its covering interface lookup.
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Route_ConcreteFragment_StandInField_From_NonOpaque_Root()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              allMedia {
                id
                ... on Book { isbn views }
              }
            }
            """);

        // assert
        // "allMedia" is served by the concrete-aware schema A, so identity is local; the projected
        // field "views" under the concrete fragment is routed to the stand-in schema B.
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Prefer_CoveringAbstractLookup_Over_ConcreteFanOut()
    {
        // arrange
        var schema = ComposeSchema(OpaqueProductSchema, ProductLookupSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              product {
                ... on Bread {
                  id
                }
              }
            }
            """);

        // assert
        // The opaque stand-in cannot provide a concrete typename. The covering Product lookup
        // must therefore run at $.product; the Bread lookup at $.product<Bread> would be skipped
        // before identity has been recovered.
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_PreserveAliasedNestedInterfaceObjectStandIn()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              container {
                aliasedMedia: media {
                  id
                  views
                }
              }
            }
            """);

        // assert
        var operationNode = Assert.Single(plan.AllNodes.OfType<OperationExecutionNode>());
        var container = operationNode.ResultSelectionSet.TryGetChild("container");
        Assert.NotNull(container);
        var media = container.TryGetChild("aliasedMedia");
        Assert.NotNull(media);
        Assert.True(media.ProducesOpaqueElements);
    }

    [Fact]
    public void Plan_Should_Fail_When_InterfaceObjectHasNoResolvableLookupAndNoPossibleType()
    {
        // arrange
        var schema = ComposeInterfaceObjectSchema(
            NonResolvableSchemaB,
            allowNonResolvableInterfaceObjects: true);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(
                schema,
                """
                query {
                  a {
                    field
                  }
                }
                """));

        // assert
        exception.Message.MatchInlineSnapshot("No possible plan was found.");
    }

    [Fact]
    public void Plan_Should_UseCoveringAbstractLookup_When_InterfaceHasNoPossibleType()
    {
        // arrange
        var schema = ComposeInterfaceObjectSchema(
            ResolvableSchemaB,
            allowNonResolvableInterfaceObjects: false);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              a {
                field
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchStandInFields_When_InterfaceHasInaccessibleImplementor()
    {
        // arrange
        var schema = ComposeSchema(
            _ => { },
            HiddenImplementorCatalogSchema,
            HiddenImplementorExtraSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              items {
                id
                common
                extra
              }
              alive
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_RouteTypeNameToCoveringLookup_When_InterfaceHasInaccessibleImplementor()
    {
        // arrange
        var schema = ComposeSchema(
            _ => { },
            HiddenImplementorCatalogSchema,
            HiddenImplementorExtraSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              extraItems {
                __typename
                id
                extra
              }
              alive
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_RouteTypeNameToCoveringLookup_When_OnlyOtherImplementorIsInaccessible()
    {
        // arrange
        var schema = ComposeSchema(
            _ => { },
            SingleHiddenImplementorAccountsSchema,
            SingleHiddenImplementorLedgerSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              rows {
                account {
                  __typename
                  id
                  balance
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepConditionsOfFragment_When_ListBelowItIsLookedUpOnItsItems()
    {
        // arrange
        var schema = ComposeSchema(ItemSchemaA, ItemSchemaB, ItemSchemaC);

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                twins {
                  id
                }
                ... on Car @include(if: $a) {
                  t: twins {
                    title
                  }
                  twins {
                    title
                    stock
                    rating
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadListAgain_When_FragmentIsDeferred()
    {
        // arrange
        var schema = ComposeSchema(ItemSchemaA, ItemSchemaB, ItemSchemaC);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                ... @defer {
                  twins {
                    id
                  }
                  ... on Car {
                    twins {
                      title
                    }
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_SelectFieldsOfFirstReadAgain_When_ItemsHaveNoLookup()
    {
        // arrange
        var schema = ComposeSchema(ItemSchemaA, ItemPartsSchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                parts {
                  id
                }
                ... on Car {
                  parts {
                    name
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadListAsItIs_When_FirstReadSelectsObjectOnItems()
    {
        // arrange
        var schema = ComposeSchema(ItemSchemaA, ItemPartsSchemaB);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                parts {
                  id
                  owner {
                    id
                  }
                }
                ... on Car {
                  parts {
                    name
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepReadsSeparate_When_FirstReadSelectsFieldThatItsSchemaOnlyProvides()
    {
        // arrange
        var schema = ComposeSchema(ItemSchemaA, ProvidedItemSchemaB, ProvidedItemSchemaC);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                bits {
                  id
                  label
                }
                ... on Car {
                  bits {
                    name
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepTheFirstKeyResponseName_When_TheSecondReadNeedsTheKey()
    {
        // arrange
        var schema = ComposeSchema(ItemSchemaA, ProvidedItemSchemaB, ProvidedItemSchemaC);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                bits { key: id label }
                ... on Car { bits { name } }
              }
            }
            """);

        // assert
        var lookup = Assert.Single(plan.AllNodes.OfType<ApolloOperationExecutionNode>());
        System.Text.Encoding.UTF8.GetString(lookup.Operation.Value.Span).MatchInlineSnapshot(
            "query($representations: [_Any!]!) { _entities(representations: $representations) "
            + "{ ... on Item { bits { name key: id } } } }");
    }

    [Theory]
    [InlineData(
        "query($a: Boolean!) { items { id bits @include(if: $a) { id } ... on Car { bits { name } } } }",
        true,
        "bits { name id @include(if: $a) }")]
    [InlineData(
        "query($a: Boolean!) { items { id group @include(if: $a) { ... on Shelf { bits { id } } } "
        + "... on Car { group { ... on Shelf { bits { name } } } } } }",
        false,
        "bits { name id @include(if: $a) }")]
    [InlineData(
        "query($a: Boolean!) { items { id bits { ... @include(if: $a) { key: id label } } "
        + "... on Car { bits { name } } } }",
        false,
        "bits { name ... @include(if: $a) { key: id } }")]
    [InlineData(
        "query($a: Boolean!) { items { id bits @include(if: $a) { key: id } ... on Car { bits { key: name } } } }",
        false,
        "bits { key: name }")]
    [InlineData(
        "query($a: Boolean!) { items { id bits(first: 2, active: true) @include(if: $a) { id } "
        + "... on Car { bits(active: true, first: 2) { name } } } }",
        false,
        "bits(active: true, first: 2) { name id @include(if: $a) }")]
    [InlineData(
        "query($a: Boolean!) { items { id bits(filter: { first: 2, active: true }) @include(if: $a) { id } "
        + "... on Car { bits(filter: { active: true, first: 2 }) { name } } } }",
        false,
        "bits(filter: { active: true, first: 2 }) { name id @include(if: $a) }")]
    [InlineData(
        "query($a: Boolean!) { items { id chips { id ... @include(if: $a) { key: partId label } } "
        + "... on Car { chips { name } } } }",
        false,
        "chips { name id ... @include(if: $a) { key: partId } }")]
    [InlineData(
        "query($a: Boolean!) { items { id chips { id ... @include(if: $a) { key: partId label } } "
        + "... on Car { chips { key: name } } } }",
        false,
        "chips { key: name }")]
    public void Plan_Should_RespectKeyScope_When_AListIsReadAgain(
        string operation, bool namespaced, string expectedSelection)
    {
        // arrange
        var lookup = namespaced
            ? "type Query { items: [Item!]! catalog: Catalog! } "
                + "type Catalog { version: String itemById(id: ID!): Item @lookup @internal }"
            : "type Query { items: [Item!]! itemById(id: ID!): Item @lookup @internal }";
        var schema = ComposeSchema(
            ItemSchemaA,
            $$"""
            # name: b
            {{lookup}}
            type Item @interfaceObject @key(fields: "id") {
              id: ID!
              bits(first: Int, active: Boolean, filter: Filter): [Bit!]!
              chips: [Chip!]!
              group: Result
            }
            input Filter { first: Int active: Boolean }
            union Result = Shelf
            type Shelf { bits: [Bit!]! }
            type Bit @key(fields: "id") { id: ID! label: String name: String }
            type Chip @key(fields: "id partId") { id: ID! partId: ID! label: String name: String }
            """,
            """
            # name: d
            type Query {
              bitById(id: ID!): Bit @lookup @internal
              chipById(id: ID!, partId: ID!): Chip @lookup @internal
            }
            type Bit @key(fields: "id") { id: ID! rating: String }
            type Chip @key(fields: "id partId") { id: ID! partId: ID! rating: String }
            """);

        // act
        var plan = PlanOperation(schema, operation);

        // assert
        var requests = plan.AllNodes.OfType<OperationExecutionNode>().Where(n => n.SchemaName == "b").ToArray();
        Assert.Equal(2, requests.Length);
        var secondRead = Assert.Single(requests, node => !node.Source.IsRoot);
        Assert.Contains(expectedSelection, System.Text.Encoding.UTF8.GetString(secondRead.Operation.Value.Span));
    }

    private static FusionSchemaDefinition ComposeInterfaceObjectSchema(
        string schemaB,
        bool allowNonResolvableInterfaceObjects)
    {
        var options = new SchemaComposerOptions();
        options.ApolloFederationCompatibility.AllowNonResolvableInterfaceObjects =
            allowNonResolvableInterfaceObjects;

        var log = new CompositionLog();
        var result = new SchemaComposer(
            [
                new SourceSchemaText("a", NonResolvableSchemaA),
                new SourceSchemaText("b", schemaB)
            ],
            options,
            log).Compose();

        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Errors[0].Message);
        }

        return FusionSchemaDefinition.Create(result.Value.ToSyntaxNode());
    }
}
