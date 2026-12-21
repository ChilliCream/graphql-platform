using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementArrivalPathPlanningTests : FusionTestBase
{
    private const string LookupKeySchemaA =
        """
        # name: a
        type Query {
          good: X @shareable
          bad: X
        }

        type X {
          p: P @shareable
        }

        type P {
          t: T @shareable
        }

        type T {
          f(q: String @require(field: "q")): String
        }
        """;

    private const string LookupKeySchemaC =
        """
        # name: c
        type Query {
          pByK(k: String!): P @lookup @internal
        }

        type P {
          k: String @shareable
          t: T @shareable
        }

        type T {
          q: String
        }
        """;

    private const string LookupKeySchemaD =
        """
        # name: d
        type Query {
          good: X @shareable
        }

        type X {
          p: P @shareable
        }

        type P {
          k: String @shareable
        }
        """;

    private const string ViewerSchemaB =
        """
        # name: b
        type Query {
          viewer: Viewer
          otherById(id: ID!): Other @lookup @internal
        }

        type Other {
          id: ID! @shareable
          me: Viewer @shareable
        }

        type Viewer {
          t: T @shareable
        }

        type T {
          id: ID! @shareable
          x: String
        }
        """;

    private const string PartialViewerSchemaA =
        """
        # name: A
        type Query {
          viewer: Viewer @shareable
          tById(id: ID!): T @lookup @internal
        }

        type Mutation {
          doSomething: DoSomethingPayload
        }

        type DoSomethingPayload {
          viewer: Viewer @shareable
        }

        type Viewer {
          vid: String @shareable
          t: T @shareable
        }

        type T {
          id: ID! @shareable
          f(x: String @require(field: "x")): String
        }
        """;

    private const string PartialViewerSchemaB =
        """
        # name: B
        type Query {
          viewer: Viewer @shareable
          lastPayload: DoSomethingPayload @provides(fields: "viewer { vid }") @inaccessible
        }

        type DoSomethingPayload {
          viewer: Viewer @external
        }

        type Viewer {
          vid: String @external
          t: T @shareable
        }

        type T {
          id: ID! @shareable
          x: String
        }
        """;

    private const string PartialViewerSchemaC =
        """
        # name: C
        type Query {
          viewer: Viewer @shareable
        }

        type Viewer {
          vid: String @shareable
        }
        """;

    private const string ViewerRequirementSchemaB =
        """
        # name: B
        type Query {
          ping: String @shareable
        }

        type Mutation {
          doB: Payload
        }

        type Payload {
          ok: Boolean
          viewer: Viewer
        }

        type Viewer {
          vid: String @shareable
        }
        """;

    private const string ViewerRequirementSchemaD =
        """
        # name: D
        type Query {
          viewer: Viewer @shareable
        }

        type Viewer {
          vid: String @shareable
          vt: T0 @shareable
        }

        type T0 {
          f2: T2 @shareable
        }

        type T2 {
          rqD(v: ID @require(field: "id")): String
        }
        """;

    private const string ViewerRequirementSchemaE =
        """
        # name: E
        type Query {
          viewer: Viewer @shareable
        }

        type Viewer {
          vid: String @shareable
          vt: T0 @shareable
        }

        type T0 {
          f2: T2 @shareable
        }

        type T2 {
          id: ID! @shareable
        }
        """;

    private const string EarlierCallSchemaA =
        """
        # name: a
        type Query {
          root: H0 @shareable
          h2ById(id: ID!): H2 @lookup @internal
        }

        type H0 {
          id: ID! @shareable
          a: H1
        }

        type H1 {
          id: ID! @shareable
        }

        type H2 {
          id: ID! @shareable
          l: L @shareable
        }

        type L {
          f(v: String @require(field: "x")): String
        }
        """;

    private const string EarlierCallSchemaB =
        """
        # name: b
        type Query {
          root: H0 @shareable
          h1ById(id: ID!): H1 @lookup @internal
          h2ById(id: ID!): H2 @lookup @internal
        }

        type H0 {
          id: ID! @shareable
        }

        type H1 {
          id: ID! @shareable
          b: H2
        }

        type H2 {
          id: ID! @shareable
          l: L @shareable
        }

        type L {
          x: String
        }
        """;

    private const string ParentRequirementSchemaA =
        """
        # name: a
        type Query {
          root: H0
          h1ById(id: ID!): H1 @lookup @internal
        }

        type H0 {
          id: ID! @shareable
        }

        type H1 {
          id: ID! @shareable
          z: String
          l: L @shareable
        }

        type L {
          f(v: String @require(field: "x")): String
        }
        """;

    private static readonly string[] s_holderDataSchemas =
    [
        """
        # name: r
        type Query {
          x: X
          y: Y
        }

        type X {
          id: ID! @shareable
        }

        type Y {
          id: ID! @shareable
        }
        """,
        """
        # name: g1
        type Query {
          xById(id: ID!): X @lookup @internal
        }

        type X {
          id: ID! @shareable
          p: P
        }

        type P {
          sk: ID! @shareable
          tk: ID! @shareable @inaccessible
        }
        """,
        """
        # name: g2
        type Query {
          yById(id: ID!): Y @lookup @internal
        }

        type Y {
          id: ID! @shareable
          p: P
        }

        type P {
          sk: ID! @shareable
        }
        """,
        """
        # name: s
        type Query {
          pBySk(sk: ID!): P @lookup @internal
        }

        type P {
          sk: ID! @shareable
          fp: T @shareable
        }

        type T {
          id: ID! @shareable
          f(r: String @require(field: "r")): String
        }
        """,
        """
        # name: tt
        type Query {
          pByTk(tk: ID!): P @lookup @internal
          tById(id: ID!): T @lookup @internal
        }

        type P {
          tk: ID! @shareable @inaccessible
          fp: T @shareable
        }

        type T {
          id: ID! @shareable
          r: String
        }
        """
    ];

    [Fact]
    public void Plan_Should_FetchLookupKeyByReTraversingPath_When_PathExistsInKeySchema()
    {
        // arrange
        var schema = ComposeLookupKeySchema();

        // act
        var plan = PlanOperation(schema, "{ good { p { t { f } } } }");

        // assert
        MatchSnapshot(plan);
    }

    [Theory]
    [InlineData("{ bad { p { t { f } } } }")]
    [InlineData("{ bad { p { t { q } } } }")]
    [InlineData("{ bad { p { k } } }")]
    public void Plan_Should_Fail_When_PathDoesNotExistInKeySchema(string operation)
    {
        // arrange
        var schema = ComposeLookupKeySchema();

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => PlanOperation(schema, operation));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_FetchNestedLookupKeyByReTraversingPath_When_PathExistsInKeySchema()
    {
        // arrange
        var schema = ComposeNestedLookupKeySchema();

        // act
        var plan = PlanOperation(schema, "{ viaA { q { p { f } } } }");

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Fail_When_PathDoesNotExistInNestedKeySchema()
    {
        // arrange
        var schema = ComposeNestedLookupKeySchema();

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ viaB { q { p { f } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Theory]
    [InlineData("Mutation", "mutation", "doSomething { something viewer { t { f } } }")]
    [InlineData("Mutation", "mutation", "doOther { me { t { f } } }")]
    [InlineData("Subscription", "subscription", "doSomething { something viewer { t { f } } }")]
    [InlineData("Subscription", "subscription", "doOther { me { t { f } } }")]
    public void Plan_Should_FetchRequirement_When_ViewerIsReRootedOrParentHasLookup(
        string rootType,
        string operationType,
        string selection)
    {
        // arrange
        var schema = ComposeSchema(
            _ => { },
            $$"""
            # name: a
            type Query {
              tById(id: ID!): T @lookup @internal
            }

            type {{rootType}} {
              doSomething: DoSomethingPayload
              doOther: Other
            }

            type DoSomethingPayload {
              something: Int
              viewer: Viewer
            }

            type Other {
              id: ID! @shareable
              me: Viewer @shareable
            }

            type Viewer {
              t: T @shareable
            }

            type T {
              id: ID! @shareable
              f(x: String @require(field: "x")): String
            }
            """,
            ViewerSchemaB);

        // act
        var plan = PlanOperation(schema, $"{operationType} {{ {selection} }}");

        // assert
        new YamlOperationPlanFormatter().Format(plan).MatchSnapshot(
            postFix: $"{operationType}_{selection.Split(' ')[0]}",
            extension: ".yaml");
    }

    [Theory]
    [InlineData("mutation { doSomething { viewer { t { f } } } }", false)]
    [InlineData("mutation { doSomething { viewer { t { x } } } }", false)]
    [InlineData("mutation { doSomething { viewer { t { f } } } }", true)]
    [InlineData("mutation { doSomething { viewer { t { x } } } }", true)]
    public void Plan_Should_Fail_When_ViewerFieldIsPartialInQueryViewerSchema(
        string operation,
        bool otherSchemaLacksViewerField)
    {
        // arrange
        string[] sourceSchemas = otherSchemaLacksViewerField
            ? [PartialViewerSchemaA, PartialViewerSchemaB, PartialViewerSchemaC]
            : [PartialViewerSchemaA, PartialViewerSchemaB];
        var schema = ComposeSchema(
            options =>
            {
                const string path =
                    "A:Mutation.doSomething<DoSomethingPayload> -> A:DoSomethingPayload.viewer<Viewer> -> A:Viewer.t<T>";
                options.Satisfiability.IgnoredNonAccessibleFields["T.f"] = [path];
                options.Satisfiability.IgnoredNonAccessibleFields["T.x"] = [path];
            },
            sourceSchemas);

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => PlanOperation(schema, operation));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_FetchRequirementWithoutHolderData_When_KeyOfOtherSchemaIsHeld()
    {
        // arrange
        var schema = ComposeHolderDataSchema();

        // act
        var plan = PlanOperation(schema, "{ x { p { fp { f } } } }");

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Fail_When_RequirementNeedsHolderDataAndKeyOfOtherSchemaIsNotHeld()
    {
        // arrange
        var schema = ComposeHolderDataSchema();

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ y { p { fp { f } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_Fail_When_RequirementIsOnlyProvidedBelowObjectHeldWithRequiringSchema()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["T.f"] =
                ["S:Query.x<X> -> S:X.p<P> -> S:P.t<T>"],
            """
            # name: s
            type Query {
              x: X @shareable
            }

            type X {
              id: ID! @shareable
              p: P @shareable
            }

            type P {
              id: ID! @shareable
              t: T
            }

            type T {
              id: ID! @shareable
              f(r: String @require(field: "r")): String
            }
            """,
            """
            # name: q
            type Query {
              xById(id: ID!): X @lookup @internal
              pById(id: ID!): P @lookup @internal
            }

            type X {
              id: ID! @shareable
              p: P @shareable @provides(fields: "t { id }")
            }

            type P {
              id: ID! @shareable
              t: T @external
            }

            type T {
              id: ID! @external
              r: String
            }
            """,
            """
            # name: z
            type Query {
              x: X @shareable
            }

            type X {
              p: P @shareable
            }

            type P {
              id: ID! @shareable
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ x { p { t { f } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_Fail_When_HoldingCallOfRequirementNeedsDataOfRequiringSchema()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["T.f"] =
            [
                "S:Query.a<A> -> S:A.b<B> -> S:B.t<T>",
                "S:Query.a<A> -> S:A.b<B> -> H:B.t<T>"
            ],
            """
            # name: s
            type Query {
              a: A
              bById(id: ID!): B @lookup @internal
            }

            type A {
              id: ID!
              b: B
            }

            type B {
              id: ID! @shareable
              t: T @shareable
            }

            type T {
              id: ID! @shareable
              f(r: String @require(field: "r")): String
            }
            """,
            """
            # name: h
            type Query {
              bById(id: ID!): B @lookup @internal
            }

            type B {
              id: ID! @shareable
              t: T @shareable
            }

            type T {
              id: ID! @shareable
              r: String
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ a { b { t { f } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_Fail_When_ReRootedViewerCallTakesRequirementFromOtherReRootedCall()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["T2.rqD"] =
            [
                "B:Mutation.doB<Payload> -> B:Payload.viewer<Viewer> -> D:Viewer.vt<T0> -> D:T0.f2<T2>",
                "B:Mutation.doB<Payload> -> B:Payload.viewer<Viewer> -> D:Viewer.vt<T0> -> E:T0.f2<T2>"
            ],
            ViewerRequirementSchemaB,
            ViewerRequirementSchemaD,
            ViewerRequirementSchemaE);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "mutation { doB { viewer { vt { f2 { rqD } } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_FetchRequirementFromQueryRoot_When_ViewerIsNotReRooted()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["T2.rqD"] =
            [
                "B:Mutation.doB<Payload> -> B:Payload.viewer<Viewer> -> D:Viewer.vt<T0> -> D:T0.f2<T2>",
                "B:Mutation.doB<Payload> -> B:Payload.viewer<Viewer> -> D:Viewer.vt<T0> -> E:T0.f2<T2>"
            ],
            ViewerRequirementSchemaB,
            ViewerRequirementSchemaD,
            ViewerRequirementSchemaE);

        // act
        var plan = PlanOperation(schema, "{ viewer { vt { f2 { rqD } } } }");

        // assert
        MatchInline(
            plan,
            """
            id: 90fa2c7ab93900f2c273351dd833ab75754aef34c827e279e259d1c63ce8e37b
            operation:
              - document: |
                  {
                    viewer {
                      vt {
                        f2 {
                          rqD
                          id @fusion__requirement
                        }
                      }
                    }
                  }
                kind: Query
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 2
            expandedNodes: 6
            nodes:
              - id: 1
                type: Operation
                schema: E
                operation:
                  name: Op_123456789101112_1
                  kind: Query
                  document: |
                    query Op_123456789101112_1 {
                      viewer {
                        vt {
                          f2 {
                            id
                          }
                        }
                      }
                    }
                  hash: 5817e56f424ee30dbbfc9e854fb317df581f26a3ab9a1940fc90e56fc8577bcc
                  shortHash: 5817e56f
                  xxHash: 10959179145886273944
                resultSelectionSet: >-
                  { viewer { vt { f2 { id } } } }
              - id: 2
                type: Operation
                schema: D
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_v: ID) {
                      viewer {
                        vt {
                          f2 {
                            rqD(v: $__fusion_1_v)
                          }
                        }
                      }
                    }
                  hash: fb16c50bfe9bb1990b04def0c3afb639c1583873a4eb2e71d68564d4a9ae108f
                  shortHash: fb16c50b
                  xxHash: 14272841142108001005
                resultSelectionSet: >-
                  { viewer { vt { f2 { rqD } } } }
                requirements:
                  - name: __fusion_1_v
                    type: ID
                    path: $.viewer.vt.f2
                    selectionMap: >-
                      id
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_FetchRequirementFromMutationCall_When_ViewerIsReRooted()
    {
        // arrange
        var schema = ComposeSchema(
            _ => { },
            """
            # name: B
            type Query {
              ping: String @shareable
            }

            type Mutation {
              doB: Payload
            }

            type Payload {
              ok: Boolean
              viewer: Viewer
            }

            type Viewer {
              vid: String @shareable
              vt: T0 @shareable
            }

            type T0 {
              f2: T2 @shareable
            }

            type T2 {
              id: ID! @shareable
            }
            """,
            ViewerRequirementSchemaD,
            ViewerRequirementSchemaE);

        // act
        var plan = PlanOperation(schema, "mutation { doB { viewer { vt { f2 { rqD } } } } }");

        // assert
        MatchInline(
            plan,
            """
            id: fe57adedbeb216c2a2fb892f9c2ed62acf7ccdb36ffebee19f5106fd18c14364
            operation:
              - document: |
                  mutation {
                    doB {
                      viewer {
                        vt {
                          f2 {
                            rqD
                            id @fusion__requirement
                          }
                        }
                      }
                    }
                  }
                kind: Mutation
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 1
            expandedNodes: 4
            nodes:
              - id: 1
                type: Operation
                schema: B
                operation:
                  name: Op_123456789101112_1
                  kind: Mutation
                  document: |
                    mutation Op_123456789101112_1 {
                      doB {
                        viewer {
                          vt {
                            f2 {
                              id
                            }
                          }
                        }
                      }
                    }
                  hash: cac8c6535a98374d18c5c82f9ad1c587c3639ca371d6b30e6816cdc61577ce74
                  shortHash: cac8c653
                  xxHash: 6209407811876964816
                resultSelectionSet: >-
                  { doB { viewer { vt { f2 { id } } } } }
              - id: 2
                type: Operation
                schema: D
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_v: ID) {
                      viewer {
                        vt {
                          f2 {
                            rqD(v: $__fusion_1_v)
                          }
                        }
                      }
                    }
                  hash: fb16c50bfe9bb1990b04def0c3afb639c1583873a4eb2e71d68564d4a9ae108f
                  shortHash: fb16c50b
                  xxHash: 14272841142108001005
                resultSelectionSet: >-
                  { vt { f2 { rqD } } }
                source: $.viewer
                target: $.doB.viewer.vt.f2
                requirements:
                  - name: __fusion_1_v
                    type: ID
                    path: $.doB.viewer.vt.f2.viewer.vt.f2
                    selectionMap: >-
                      id
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_FetchRequiredDataThroughLookup_When_LookupKeyBelowRequirementSelectsRequiringField()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              xById(id: ID!): X @lookup @internal
            }

            type X {
              id: ID! @shareable
              t: T @shareable
            }

            type T {
              id: ID! @shareable
              f(z: String @require(field: "n.z")): String
            }
            """,
            """
            # name: b
            type Query {
              x: X @shareable
            }

            type X {
              id: ID! @shareable
              t: T @shareable
            }

            type T {
              id: ID! @shareable
              n: N @shareable
            }

            type N {
              id: ID! @shareable
            }
            """,
            """
            # name: c
            type Query {
              nByK(k: String!): N @lookup @internal
            }

            type N {
              k: String! @shareable
              z: String @shareable
            }
            """,
            """
            # name: d
            type Query {
              xById(id: ID!): X @lookup @internal
            }

            type X {
              id: ID! @shareable
              t: T @shareable
            }

            type T {
              id: ID! @shareable
              n: N @shareable
            }

            type N {
              k(w: String @require(field: "w")): String! @shareable
            }
            """,
            """
            # name: e
            type Query {
              x: X @shareable
            }

            type X {
              id: ID! @shareable
              t: T @shareable
            }

            type T {
              id: ID! @shareable
              n: N @shareable
            }

            type N {
              w: String
            }
            """,
            """
            # name: g
            type Query {
              nById(id: ID!): N @lookup @internal
            }

            type N {
              id: ID! @shareable
              z: String @shareable
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ x { t { f } } }");

        // assert
        MatchInline(
            plan,
            """
            id: 24ee721fb319ccc9004716a85831304a57b346d01f69e4c2d0a947c1f1b5721b
            operation:
              - document: |
                  {
                    x {
                      t {
                        f
                        n @fusion__requirement {
                          z @fusion__requirement
                          id @fusion__requirement
                        }
                      }
                      id @fusion__requirement
                    }
                  }
                kind: Query
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 4
            expandedNodes: 20
            nodes:
              - id: 2
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_id: ID!, $__fusion_2_z: String) {
                      xById(id: $__fusion_1_id) {
                        t {
                          f(z: $__fusion_2_z)
                        }
                      }
                    }
                  hash: 426d3ecc2a033cd45f9f86f75457f03497cdc55d47d124d39ee86cc7f5694693
                  shortHash: 426d3ecc
                  xxHash: 12699420914944605585
                lookupTypeName: X
                resultSelectionSet: >-
                  { t { f } }
                source: $.xById
                target: $.x
                requirements:
                  - name: __fusion_1_id
                    type: ID!
                    path: $.x
                    selectionMap: >-
                      id
                  - name: __fusion_2_z
                    type: String
                    path: $.x.t
                    selectionMap: >-
                      n.z
                dependencies:
                  - id: 3
                  - id: 5
              - id: 3
                type: Operation
                schema: g
                operation:
                  name: Op_123456789101112_3
                  kind: Query
                  document: |
                    query Op_123456789101112_3($__fusion_3_id: ID!) {
                      nById(id: $__fusion_3_id) {
                        z
                      }
                    }
                  hash: c10630f6b4929fd93c4229a29aa7add7c7a6356f75db462a7e4f336407ca8505
                  shortHash: c10630f6
                  xxHash: 5808778060433549538
                lookupTypeName: N
                resultSelectionSet: >-
                  { z }
                source: $.nById
                target: $.x.t.n
                requirements:
                  - name: __fusion_3_id
                    type: ID!
                    path: $.x.t.n
                    selectionMap: >-
                      id
                dependencies:
                  - id: 5
              - id: 1
                type: Operation
                schema: b
                operation:
                  name: Op_123456789101112_1
                  kind: Query
                  document: |
                    query Op_123456789101112_1 {
                      x {
                        t {
                          n {
                            __typename
                          }
                        }
                        id
                      }
                    }
                  hash: 160741bb4add382f84fa7f071cd9da32b1239bada19ad894d75b180fec2c7732
                  shortHash: 160741bb
                  xxHash: 5870523207090737025
                resultSelectionSet: >-
                  { x { t { __typename n } id } }
                batchingGroupId: 5
              - id: 4
                type: Operation
                schema: b
                operation:
                  name: Op_123456789101112_4
                  kind: Query
                  document: |
                    query Op_123456789101112_4 {
                      x {
                        t {
                          n {
                            id
                          }
                        }
                      }
                    }
                  hash: 15d76e1689817dfe29fecf4c85662995e4c8505bb545a47d45de3c007318caf7
                  shortHash: 15d76e16
                  xxHash: 7336655642061676120
                resultSelectionSet: >-
                  { x { t { n } } }
                batchingGroupId: 5
            """);
    }

    [Fact]
    public void Plan_Should_EnterEventStreamObjectAgain_When_MessageHoldsLookupKey()
    {
        // arrange
        var schema = ComposeSchema(
            _ => { },
            """
            # name: a
            type Query {
              t2ById(id: ID!): T2 @lookup @internal
            }

            type Subscription {
              ev: T2 @eventStream(topics: ["e"], message: "{ id f2 { __typename } }")
            }

            type T2 {
              id: ID!
              f2: T3
            }

            type T3 {
              s0: String
            }
            """,
            """
            # name: b
            type Query {
              ping: String
            }
            """);

        // act
        var plan = PlanOperation(schema, "subscription { ev { f2 { s0 } } }");

        // assert
        MatchInline(
            plan,
            """
            id: 4734c0f0b12a20d6bb6d8afab6a90b8772cad4ed9fb85e3453efbef5cfc626a9
            operation:
              - document: |
                  subscription {
                    ev {
                      f2 {
                        s0
                      }
                      id @fusion__requirement
                    }
                  }
                kind: Subscription
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 1
            expandedNodes: 3
            nodes:
              - id: 1
                type: EventStream
                fieldName: ev
                resultSelectionSet: >-
                  { ev }
                eventStream:
                  schema: a
                  topics: [e]
                  message: "{ id f2 { __typename } }"
              - id: 2
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_id: ID!) {
                      t2ById(id: $__fusion_1_id) {
                        f2 {
                          s0
                        }
                      }
                    }
                  hash: 95e409487c173a2bd33f93c11923fa4710143c1c883d6b87ff3fabf45992531d
                  shortHash: "95e40948"
                  xxHash: 3062728853824666812
                lookupTypeName: T2
                resultSelectionSet: >-
                  { f2 }
                source: $.t2ById
                target: $.ev
                requirements:
                  - name: __fusion_1_id
                    type: ID!
                    path: $.ev
                    selectionMap: >-
                      id
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_EnterAncestorOfEventStreamObjectAgain_When_MessageHoldsLookupKey()
    {
        // arrange
        var schema = ComposeSchema(
            _ => { },
            """
            # name: a
            type Query {
              t1ById(id: ID!): T1 @lookup @internal
            }

            type Subscription {
              ev: T1 @eventStream(topics: ["e"], message: "{ id f1 { f2 { __typename } } }")
            }

            type T1 {
              id: ID!
              f1: T2
            }

            type T2 {
              f2: T3
            }

            type T3 {
              s0: String
            }
            """,
            """
            # name: b
            type Query {
              ping: String
            }
            """);

        // act
        var plan = PlanOperation(schema, "subscription { ev { f1 { f2 { s0 } } } }");

        // assert
        MatchInline(
            plan,
            """
            id: 86e1fb8d39aac563814a5094dd1281d4ce5c0ac187af2415a567189cd54daccc
            operation:
              - document: |
                  subscription {
                    ev {
                      f1 {
                        f2 {
                          s0
                        }
                      }
                      id @fusion__requirement
                    }
                  }
                kind: Subscription
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 1
            expandedNodes: 3
            nodes:
              - id: 1
                type: EventStream
                fieldName: ev
                resultSelectionSet: >-
                  { ev }
                eventStream:
                  schema: a
                  topics: [e]
                  message: "{ id f1 { f2 { __typename } } }"
              - id: 2
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_id: ID!) {
                      t1ById(id: $__fusion_1_id) {
                        f1 {
                          f2 {
                            s0
                          }
                        }
                      }
                    }
                  hash: bb988b5aa433de19549f7b90c639029cd8f1a988a737bc142776e821d066d94a
                  shortHash: bb988b5a
                  xxHash: 2377879541916926767
                lookupTypeName: T1
                resultSelectionSet: >-
                  { f1 }
                source: $.t1ById
                target: $.ev
                requirements:
                  - name: __fusion_1_id
                    type: ID!
                    path: $.ev
                    selectionMap: >-
                      id
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_Fail_When_ReRootedViewerCallTakesRequirementThroughLookupKeyedByOtherReRootedCall()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["T2.rqD"] =
            [
                "B:Mutation.doB<Payload> -> B:Payload.viewer<Viewer> -> D:Viewer.vt<T0> -> D:T0.f2<T2>",
                "B:Mutation.doB<Payload> -> B:Payload.viewer<Viewer> -> D:Viewer.vt<T0> -> E:T0.f2<T2>"
            ],
            ViewerRequirementSchemaB,
            """
            # name: D
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              vid: String @shareable
              vt: T0 @shareable
            }

            type T0 {
              f2: T2 @shareable
            }

            type T2 {
              id: ID! @shareable
              rqD(v: String @require(field: "s")): String
            }
            """,
            """
            # name: E
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              vid: String @shareable
              vt: T0 @shareable
            }

            type T0 {
              f2: T2 @shareable
            }

            type T2 {
              id: ID! @shareable
              s: String @shareable
            }
            """,
            """
            # name: G
            type Query {
              t2ById(id: ID!): T2 @lookup @internal
            }

            type T2 {
              id: ID! @shareable
              s: String @shareable
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "mutation { doB { viewer { vt { f2 { rqD } } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_Fail_When_MutationCallTakesRequirementFromReRootedCall()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["T2.rqB"] =
            [
                "E:Query.viewer<Viewer> -> E:Viewer.vt<T0> -> E:T0.f2<T2>",
                "B:Mutation.doB<Payload> -> B:Payload.viewer<Viewer> -> B:Viewer.vt<T0> -> B:T0.f2<T2>",
                "B:Mutation.doB<Payload> -> B:Payload.viewer<Viewer> -> B:Viewer.vt<T0> -> E:T0.f2<T2>"
            ],
            """
            # name: B
            type Query {
              ping: String @shareable
            }

            type Mutation {
              doB: Payload
            }

            type Payload {
              ok: Boolean
              viewer: Viewer
            }

            type Viewer {
              vid: String @shareable
              vt: T0 @shareable
            }

            type T0 {
              f2: T2 @shareable
            }

            type T2 {
              id: ID! @shareable
              rqB(v: String @require(field: "s")): String
            }
            """,
            """
            # name: E
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              vid: String @shareable
              vt: T0 @shareable
            }

            type T0 {
              f2: T2 @shareable
            }

            type T2 {
              id: ID! @shareable
              s: String
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "mutation { doB { viewer { vt { f2 { rqB } } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_ReadOmittedLookupKeyFromMessage_When_EventStreamObjectHasOwnLookup()
    {
        // arrange
        var schema = ComposeSchema(
            options =>
            {
                var ignored = options.Satisfiability.IgnoredNonAccessibleFields;
                ignored["T3.id"] = ["A:Subscription.ev<T2> -> A:T2.f2<T3>"];
                ignored["T3.s0"] = ["A:Subscription.ev<T2> -> A:T2.f2<T3>"];
            },
            """
            # name: a
            type Query {
              t2ById(id: ID!): T2 @lookup @internal
              t3ById(id: ID!): T3 @lookup @internal
            }

            type Subscription {
              ev: T2 @eventStream(topics: ["e"], message: "{ id f2 { __typename } }")
            }

            type T2 {
              id: ID!
              s0: String
              f2: T3
            }

            type T3 {
              id: ID!
              s0: String
            }
            """,
            """
            # name: b
            type Query {
              ping: String
            }
            """);

        // act
        var plan = PlanOperation(schema, "subscription { ev { f2 { s0 } } }");

        // assert
        MatchInline(
            plan,
            """
            id: 5b46537240cfb3b530ad95f7f46316129c0cb6f5120bc70fd880b5ef9c16bf68
            operation:
              - document: |
                  subscription {
                    ev {
                      f2 {
                        s0
                        id @fusion__requirement
                      }
                    }
                  }
                kind: Subscription
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 1
            expandedNodes: 3
            nodes:
              - id: 1
                type: EventStream
                fieldName: ev
                resultSelectionSet: >-
                  { ev }
                eventStream:
                  schema: a
                  topics: [e]
                  message: "{ id f2 { __typename } }"
              - id: 2
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_id: ID!) {
                      t3ById(id: $__fusion_1_id) {
                        s0
                      }
                    }
                  hash: e4d0d3816be57040506104261aa889384d93c64c9b929ba83b8664c58d75a31b
                  shortHash: e4d0d381
                  xxHash: 17782911767510701253
                lookupTypeName: T3
                resultSelectionSet: >-
                  { s0 }
                source: $.t3ById
                target: $.ev.f2
                requirements:
                  - name: __fusion_1_id
                    type: ID!
                    path: $.ev.f2
                    selectionMap: >-
                      id
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_ReadOmittedLookupKeyFromMessage_When_HoldingSchemaServesLookupKey()
    {
        // arrange
        var schema = ComposeSchema(
            options =>
            {
                var ignored = options.Satisfiability.IgnoredNonAccessibleFields;
                ignored["T1.k"] = ["A:Subscription.ev<T1>"];
                ignored["T3.s0"] = ["A:Subscription.ev<T1> -> A:T1.f1<T2> -> A:T2.f2<T3>"];
            },
            """
            # name: a
            type Query {
              ping: String @shareable
              t1ByK(k: String!): T1 @lookup @internal
            }

            type Subscription {
              ev: T1 @eventStream(topics: ["e"], message: "{ id f1 { f2 { __typename } } }")
            }

            type T1 {
              id: ID! @shareable
              k: String! @shareable
              f1: T2
            }

            type T2 {
              f2: T3
            }

            type T3 {
              s0: String
            }
            """,
            """
            # name: x
            type Query {
              ping: String @shareable
              t1ById(id: ID!): T1 @lookup @internal
            }

            type T1 {
              id: ID! @shareable
              k: String! @shareable
            }
            """);

        // act
        var plan = PlanOperation(schema, "subscription { ev { f1 { f2 { s0 } } } }");

        // assert
        MatchInline(
            plan,
            """
            id: 920563a3c469617c4b773946573abd1c8839929c90cef48fc9af496b321c212c
            operation:
              - document: |
                  subscription {
                    ev {
                      f1 {
                        f2 {
                          s0
                        }
                      }
                      k @fusion__requirement
                    }
                  }
                kind: Subscription
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 1
            expandedNodes: 3
            nodes:
              - id: 1
                type: EventStream
                fieldName: ev
                resultSelectionSet: >-
                  { ev }
                eventStream:
                  schema: a
                  topics: [e]
                  message: "{ id f1 { f2 { __typename } } }"
              - id: 2
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_k: String!) {
                      t1ByK(k: $__fusion_1_k) {
                        f1 {
                          f2 {
                            s0
                          }
                        }
                      }
                    }
                  hash: 4ab47174825dc3a4f35ce1e28ea9f92a585d5b7684a54fcf115eff666314bd7c
                  shortHash: 4ab47174
                  xxHash: 14165290453685172221
                lookupTypeName: T1
                resultSelectionSet: >-
                  { f1 }
                source: $.t1ByK
                target: $.ev
                requirements:
                  - name: __fusion_1_k
                    type: String!
                    path: $.ev
                    selectionMap: >-
                      k
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_ReadOmittedLookupKeyFromMessage_When_LookupOfOtherSchemaHasKeyServedByHoldingSchema()
    {
        // arrange
        var schema = ComposeSchema(
            options =>
            {
                var ignored = options.Satisfiability.IgnoredNonAccessibleFields;
                ignored["T1.id"] = ["A:Subscription.ev<T0> -> A:T0.f1<T1>"];
                ignored["T1.z"] = ["A:Subscription.ev<T0> -> A:T0.f1<T1>"];
            },
            """
            # name: a
            type Query {
              ping: String @shareable
              t0ById(id: ID!): T0 @lookup @internal
            }

            type Subscription {
              ev: T0 @eventStream(topics: ["e"], message: "{ id f1 { __typename } }")
            }

            type T0 {
              id: ID!
              f1: T1
            }

            type T1 {
              id: ID! @shareable
              z: String @shareable
              f2: T0
            }
            """,
            """
            # name: x
            type Query {
              ping: String @shareable
              t1ById(id: ID!): T1 @lookup @internal
            }

            type T1 {
              id: ID! @shareable
              z: String @shareable
            }
            """);

        // act
        var plan = PlanOperation(schema, "subscription { ev { f1 { z } } }");

        // assert
        MatchInline(
            plan,
            """
            id: 33839bb19b8e697471ca741101bae4482c38400ecca3853d89f4dc30fec6e899
            operation:
              - document: |
                  subscription {
                    ev {
                      f1 {
                        z
                      }
                      id @fusion__requirement
                    }
                  }
                kind: Subscription
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 2
            expandedNodes: 5
            nodes:
              - id: 1
                type: EventStream
                fieldName: ev
                resultSelectionSet: >-
                  { ev }
                eventStream:
                  schema: a
                  topics: [e]
                  message: "{ id f1 { __typename } }"
              - id: 2
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_id: ID!) {
                      t0ById(id: $__fusion_1_id) {
                        f1 {
                          z
                        }
                      }
                    }
                  hash: d594ba8b6cdb667d525dfb758ef164ad56d6fed3e15cced0eeb8d83dc0204daa
                  shortHash: d594ba8b
                  xxHash: 17376870319397999252
                lookupTypeName: T0
                resultSelectionSet: >-
                  { f1 }
                source: $.t0ById
                target: $.ev
                requirements:
                  - name: __fusion_1_id
                    type: ID!
                    path: $.ev
                    selectionMap: >-
                      id
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_ReadOmittedLookupKeyFromMessage_When_LookupOfOtherSchemaSortsBeforeHoldingSchemaLookup()
    {
        // arrange
        var schema = ComposeSchema(
            options =>
            {
                var ignored = options.Satisfiability.IgnoredNonAccessibleFields;
                ignored["T.f"] = ["B:Subscription.ev<T>"];
                ignored["T.s"] = ["B:Subscription.ev<T>"];
            },
            """
            # name: a
            type Query {
              ping: String @shareable
              tByS(s: String!): T @lookup @internal
            }

            type T {
              s: String @shareable
              f: String @shareable
            }
            """,
            """
            # name: b
            type Query {
              ping: String @shareable
              tById(id: ID!): T @lookup @internal
            }

            type Subscription {
              ev: T @eventStream(topics: ["e"], message: "{ id }")
            }

            type T {
              id: ID! @shareable
              s: String @shareable
              f: String @shareable
            }
            """);

        // act
        var plan = PlanOperation(schema, "subscription { ev { f } }");

        // assert
        MatchInline(
            plan,
            """
            id: 5f051ee05883910b482ad075067e0cad43bf5f1a45849c6bf21e4c15e1a171e7
            operation:
              - document: |
                  subscription {
                    ev {
                      f
                      s @fusion__requirement
                    }
                  }
                kind: Subscription
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 2
            expandedNodes: 5
            nodes:
              - id: 1
                type: EventStream
                fieldName: ev
                resultSelectionSet: >-
                  { ev }
                eventStream:
                  schema: b
                  topics: [e]
                  message: "{ id }"
              - id: 2
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_s: String!) {
                      tByS(s: $__fusion_1_s) {
                        f
                      }
                    }
                  hash: 24fa99f934d8d4021ba2130012c455d5b87ba3b3f57f1afc590234d95a08d29b
                  shortHash: 24fa99f9
                  xxHash: 14124351663218411975
                lookupTypeName: T
                resultSelectionSet: >-
                  { f }
                source: $.tByS
                target: $.ev
                requirements:
                  - name: __fusion_1_s
                    type: String!
                    path: $.ev
                    selectionMap: >-
                      s
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_ReadOmittedLookupKeyFromMessage_When_LookupWithHeldKeySortsAfterLookupReadingOmittedKey()
    {
        // arrange
        var schema = ComposeSchema(
            options =>
            {
                var ignored = options.Satisfiability.IgnoredNonAccessibleFields;
                ignored["T.f"] = ["A:Subscription.ev<T>"];
                ignored["T.s"] = ["A:Subscription.ev<T>"];
            },
            """
            # name: a
            type Query {
              ping: String @shareable
              holderById(id: ID!): T @lookup @internal
            }

            type Subscription {
              ev: T @eventStream(topics: ["e"], message: "{ id }")
            }

            type T {
              id: ID! @shareable
              s: String @shareable
            }
            """,
            """
            # name: b
            type Query {
              ping: String @shareable
              tByS(s: String!): T @lookup @internal
            }

            type T {
              s: String @shareable
              f: String @shareable
            }
            """,
            """
            # name: c
            type Query {
              ping: String @shareable
              tById(id: ID!): T @lookup @internal
            }

            type T {
              id: ID! @shareable
              f: String @shareable
            }
            """);

        // act
        var plan = PlanOperation(schema, "subscription { ev { f } }");

        // assert
        MatchInline(
            plan,
            """
            id: dda347747085e96fee277c486315f7f22430dcde323063df09a395f864bac69d
            operation:
              - document: |
                  subscription {
                    ev {
                      f
                      s @fusion__requirement
                    }
                  }
                kind: Subscription
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 2
            expandedNodes: 5
            nodes:
              - id: 1
                type: EventStream
                fieldName: ev
                resultSelectionSet: >-
                  { ev }
                eventStream:
                  schema: a
                  topics: [e]
                  message: "{ id }"
              - id: 2
                type: Operation
                schema: b
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2($__fusion_1_s: String!) {
                      tByS(s: $__fusion_1_s) {
                        f
                      }
                    }
                  hash: 24fa99f934d8d4021ba2130012c455d5b87ba3b3f57f1afc590234d95a08d29b
                  shortHash: 24fa99f9
                  xxHash: 14124351663218411975
                lookupTypeName: T
                resultSelectionSet: >-
                  { f }
                source: $.tByS
                target: $.ev
                requirements:
                  - name: __fusion_1_s
                    type: String!
                    path: $.ev
                    selectionMap: >-
                      s
                dependencies:
                  - id: 1
            """);
    }

    [Fact]
    public void Plan_Should_FetchRequirement_When_RequirementDataDependsOnEarlierCallOfRequiringSchema()
    {
        // arrange
        var schema = ComposeSchema(EarlierCallSchemaA, EarlierCallSchemaB);

        // act
        var plan = PlanOperation(schema, "{ root { a { b { l { f } } } } }");

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchNestedRequirement_When_RequirementDataDependsOnEarlierCallOfRequiringSchema()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              root: H0 @shareable
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H0 {
              id: ID! @shareable
              a: H1
            }

            type H1 {
              id: ID! @shareable
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              f(v: String @require(field: "m.x")): String
            }
            """,
            """
            # name: b
            type Query {
              root: H0 @shareable
              h1ById(id: ID!): H1 @lookup @internal
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H0 {
              id: ID! @shareable
            }

            type H1 {
              id: ID! @shareable
              b: H2
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              m: M
            }

            type M {
              id: ID! @shareable
            }
            """,
            """
            # name: d
            type Query {
              mById(id: ID!): M @lookup @internal
            }

            type M {
              id: ID! @shareable
              x: String
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ root { a { b { l { f } } } } }");

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Fail_When_RequirementDataDependsOnCallOfRequiringSchemaThatServesTheField()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["L.f"] =
            [
                "A:Query.root<H0> -> A:H0.a<H1> -> A:H1.l<L>",
                "A:Query.root<H0> -> A:H0.a<H1> -> B:H1.l<L>"
            ],
            """
            # name: a
            type Query {
              root: H0 @shareable
              h1ById(id: ID!): H1 @lookup @internal
            }

            type H0 {
              id: ID! @shareable
              a: H1
            }

            type H1 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              f(v: String @require(field: "x")): String
            }
            """,
            """
            # name: b
            type Query {
              root: H0 @shareable
              h1ById(id: ID!): H1 @lookup @internal
            }

            type H0 {
              id: ID! @shareable
            }

            type H1 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              x: String
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ root { a { l { f } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_Fail_When_RequirementDataNeedsLookupKeyedByCallAfterEarlierCallOfRequiringSchema()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["L.f"] =
            [
                "A:Query.root<H0> -> A:H0.a<H1> -> C:H1.c<H2> -> C:H2.l<L>",
                "A:Query.root<H0> -> A:H0.a<H1> -> C:H1.c<H2> -> A:H2.l<L>"
            ],
            EarlierCallSchemaA,
            """
            # name: b
            type Query {
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              x: String
            }
            """,
            """
            # name: c
            type Query {
              h1ById(id: ID!): H1 @lookup @internal
            }

            type H1 {
              id: ID! @shareable
              c: H2
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              y: String
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ root { a { c { l { f } } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_Fail_When_ParentSchemaCannotResolveFieldReturningObject()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["L.f"] =
            [
                "A:Query.root<H0> -> B:H0.b<H1> -> A:H1.l<L>"
            ],
            ParentRequirementSchemaA,
            """
            # name: b
            type Query {
              h0ById(id: ID!): H0 @lookup @internal
            }

            type H0 {
              id: ID! @shareable
              b: H1
            }

            type H1 {
              id: ID! @shareable
              l(z: String @require(field: "z")): L @shareable
            }

            type L {
              x: String
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ root { b { l { f } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_FetchRequirementThroughLookupOfParentSchema_When_FieldReturningObjectHasRequirement()
    {
        // arrange
        var schema = ComposeSchema(
            ParentRequirementSchemaA,
            """
            # name: b
            type Query {
              h0ById(id: ID!): H0 @lookup @internal
              h1ById(id: ID!): H1 @lookup @internal
            }

            type H0 {
              id: ID! @shareable
              b: H1
            }

            type H1 {
              id: ID! @shareable
              l(z: String @require(field: "z")): L @shareable
            }

            type L {
              x: String
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ root { b { l { f } } } }");

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchRequirementFromOtherSchema_When_ParentSchemaLacksFieldReturningObject()
    {
        // arrange
        var schema = ComposeSchema(
            EarlierCallSchemaA,
            """
            # name: b
            type Query {
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              x: String
            }
            """,
            """
            # name: c
            type Query {
              h1ById(id: ID!): H1 @lookup @internal
            }

            type H1 {
              id: ID! @shareable
              c: H2
            }

            type H2 {
              id: ID! @shareable
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ root { a { c { l { f } } } } }");

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Fail_When_ParentCallProvidesFieldReturningObject()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["L.f"] =
            [
                "A:Query.root<H0> -> A:H0.a<H1> -> B:H1.b<H2> -> A:H2.l<L>"
            ],
            EarlierCallSchemaA,
            """
            # name: b
            type Query {
              h1ById(id: ID!): H1 @lookup @internal
            }

            type H1 {
              id: ID! @shareable
              b: H2 @provides(fields: "l { x }")
            }

            type H2 {
              id: ID! @shareable
              l: L @external
            }

            type L {
              x: String @external
            }
            """,
            """
            # name: c
            type Query {
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              x: String
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ root { a { b { l { f } } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_Fail_When_OtherSchemaWithRequirementEntersParentBelowLookupOfAncestor()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["L.f"] =
            [
                "A:Query.root<H0> -> A:H0.a<H1> -> C:H1.c<H2> -> A:H2.l<L>"
            ],
            [.. CreateOtherSchemaWithRequirementSchemas(otherSchemaHasLookup: false)]);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ root { a { c { l { f } } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_FetchRequirementFromOtherSchema_When_ItEntersParentThroughLookup()
    {
        // arrange
        var schema = ComposeSchema([.. CreateOtherSchemaWithRequirementSchemas(otherSchemaHasLookup: true)]);

        // act
        var plan = PlanOperation(schema, "{ root { a { c { l { f } } } } }");

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Fail_When_RequirementDataNeedsCallsOfTwoSchemasResolvingFieldReturningObject()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["L.f"] =
            [
                "A:Query.root<H0> -> A:H0.a<H1> -> C:H1.c<H2> -> A:H2.l<L>",
                "A:Query.root<H0> -> A:H0.a<H1> -> C:H1.c<H2> -> B:H2.l<L>",
                "A:Query.root<H0> -> A:H0.a<H1> -> C:H1.c<H2> -> D:H2.l<L>"
            ],
            """
            # name: a
            type Query {
              root: H0 @shareable
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H0 {
              id: ID! @shareable
              a: H1
            }

            type H1 {
              id: ID! @shareable
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              f(v: String @require(field: "x"), w: String @require(field: "y")): String
            }
            """,
            """
            # name: b
            type Query {
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              x: String
            }
            """,
            """
            # name: c
            type Query {
              h1ById(id: ID!): H1 @lookup @internal
            }

            type H1 {
              id: ID! @shareable
              c: H2
            }

            type H2 {
              id: ID! @shareable
            }
            """,
            """
            # name: d
            type Query {
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              y: String
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ root { a { c { l { f } } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void Plan_Should_Fail_When_RequirementDataComesFromCallBelowReRootedViewer()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["L.f"] =
            [
                "M:Mutation.doIt<Payload> -> M:Payload.viewer<Viewer> -> V:Viewer.h<H> -> A:H.k<K> -> C:K.m<Mo> -> C:Mo.l<L>",
                "M:Mutation.doIt<Payload> -> M:Payload.viewer<Viewer> -> V:Viewer.h<H> -> A:H.k<K> -> C:K.m<Mo> -> A:Mo.l<L>"
            ],
            """
            # name: m
            type Query {
              ping: String
            }

            type Mutation {
              doIt: Payload
            }

            type Payload {
              ok: Boolean
              viewer: Viewer @shareable
            }

            type Viewer {
              id: ID! @shareable
            }
            """,
            """
            # name: v
            type Query {
              viewer: Viewer @shareable
            }

            type Viewer {
              id: ID! @shareable
              h: H
            }

            type H {
              id: ID! @shareable
            }
            """,
            """
            # name: a
            type Query {
              hById(id: ID!): H @lookup @internal
              mById(id: ID!): Mo @lookup @internal
            }

            type H {
              id: ID! @shareable
              k: K
            }

            type K {
              id: ID! @shareable
            }

            type Mo {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              f(v: String @require(field: "x")): String
            }
            """,
            """
            # name: c
            type Query {
              kById(id: ID!): K @lookup @internal
            }

            type K {
              id: ID! @shareable
              m: Mo
            }

            type Mo {
              id: ID! @shareable
              l: L @shareable
            }

            type L {
              x: String
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "mutation { doIt { viewer { h { k { m { l { f } } } } } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    private static FusionSchemaDefinition ComposeLookupKeySchema()
        => ComposeSchema(
            options =>
            {
                var ignored = options.Satisfiability.IgnoredNonAccessibleFields;
                ignored["P.k"] = ["A:Query.bad<X> -> A:X.p<P>"];
                ignored["T.f"] = ["A:Query.bad<X> -> A:X.p<P> -> A:P.t<T>"];
                ignored["T.q"] = ["A:Query.bad<X> -> A:X.p<P> -> A:P.t<T>"];
            },
            LookupKeySchemaA,
            LookupKeySchemaC,
            LookupKeySchemaD);

    private static FusionSchemaDefinition ComposeNestedLookupKeySchema()
        => ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["T.f"] =
                ["MAIN:Query.viaB<V> -> MAIN:V.q<U> -> MAIN:U.p<T>"],
            """
            # name: main
            type Query {
              viaA: V @shareable
              viaB: V
              tById(id: ID!): T @lookup @internal
            }

            type V {
              q: U @shareable
            }

            type U {
              id: ID!
              p: T @shareable
            }

            type T {
              id: ID! @shareable
              f(x: String @require(field: "x")): String
            }
            """,
            """
            # name: a
            type Query {
              tByK(k: String!): T @lookup @internal
            }

            type T {
              k: String! @inaccessible @shareable
              x: String @inaccessible
            }
            """,
            """
            # name: b
            type Query {
              uByKU(kU: String!): U @lookup @internal
            }

            type U {
              kU: String! @inaccessible @shareable
              p: T @shareable
            }

            type T {
              id: ID! @shareable
              k: String! @inaccessible @shareable
            }
            """,
            """
            # name: x
            type Query {
              viaA: V @shareable
            }

            type V {
              q: U @shareable
            }

            type U {
              kU: String! @inaccessible @shareable
            }
            """);

    private static FusionSchemaDefinition ComposeHolderDataSchema()
        => ComposeSchema(
            options => options.Satisfiability.IgnoredNonAccessibleFields["T.f"] =
                ["R:Query.y<Y> -> G2:Y.p<P> -> S:P.fp<T>"],
            s_holderDataSchemas);

    private static string[] CreateOtherSchemaWithRequirementSchemas(bool otherSchemaHasLookup)
    {
        var lookups = otherSchemaHasLookup
            ? "h1ById(id: ID!): H1 @lookup @internal\n  h2ById(id: ID!): H2 @lookup @internal"
            : "h1ById(id: ID!): H1 @lookup @internal";

        return
        [
            """
            # name: a
            type Query {
              root: H0 @shareable
              h2ById(id: ID!): H2 @lookup @internal
            }

            type H0 {
              id: ID! @shareable
              a: H1
            }

            type H1 {
              id: ID! @shareable
            }

            type H2 {
              id: ID! @shareable
              l: L @shareable
              pz: String
            }

            type L {
              f(v: String @require(field: "x")): String
            }
            """,
            $$"""
            # name: b
            type Query {
              {{lookups}}
            }

            type H1 {
              id: ID! @shareable
              c: H2 @shareable
            }

            type H2 {
              id: ID! @shareable
              l(p: String @require(field: "pz")): L @shareable
            }

            type L {
              x: String
            }
            """,
            """
            # name: c
            type Query {
              h1ById(id: ID!): H1 @lookup @internal
            }

            type H1 {
              id: ID! @shareable
              c: H2 @shareable
            }

            type H2 {
              id: ID! @shareable
            }
            """
        ];
    }
}
