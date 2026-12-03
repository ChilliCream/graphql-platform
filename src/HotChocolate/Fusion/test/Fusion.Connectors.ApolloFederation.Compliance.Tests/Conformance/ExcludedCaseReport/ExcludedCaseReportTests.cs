using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.ExcludedCaseReport;

[Trait("Category", "Conformance")]
public sealed class ExcludedCaseReportTests
{
    private const string OriginSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.7", import: ["@key"])

        type Query {
          plain: [Item]
          softly: [Item]
          ordered: [Item]
          reversed: [Item]
          conflicting: [Item]
          conflictingReversed: [Item]
          retired: [Item]
          retiredConflicting: [Item]
          other: Int
        }

        interface Item {
          id: ID!
        }

        type Book implements Item @key(fields: "id") {
          id: ID!
        }

        type Film implements Item @key(fields: "id") {
          id: ID!
        }
        """;

    private const string InvalidatorSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.7", import: ["@key"])

        type Book @key(fields: "id") {
          id: ID!
          wrong: String!
          soft: String
        }

        type Film @key(fields: "id") {
          id: ID!
          kept: String
          must: String!
        }
        """;

    private const string ProbeSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.7", import: ["@key", "@external", "@requires"])

        type Film @key(fields: "id") {
          id: ID!
          kept: String @external
          seen: String @requires(fields: "kept")
        }
        """;

    private const string LateSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.7", import: ["@key"])

        type Book @key(fields: "id") {
          id: ID!
          left: String
          nested: [Nested]
        }

        type Film @key(fields: "id") {
          id: ID!
          right: String
          nested: [Nested]
        }

        interface Nested {
          common: String
        }

        type Alpha implements Nested {
          common: String
          a: String!
          aa: String!
        }

        type Beta implements Nested {
          common: String
          b: String!
        }
        """;

    private const string LateOrderedDocument =
        """
        query LateOrdered {
          items: ordered { kind: __typename ... on Book { wrong left nested { ... on Alpha { a aa } ... on Beta { b } } } ... on Film { kept right nested { ... on Alpha { a aa } ... on Beta { b } } } }
          other
        }
        """;

    private const string LateReversedDocument =
        """
        query LateReversed {
          items: reversed { kind: __typename ... on Book { wrong left nested { ... on Alpha { a aa } ... on Beta { b } } } ... on Film { kept right nested { ... on Alpha { a aa } ... on Beta { b } } } }
          other
        }
        """;

    private const string RetiredParentDocument =
        """
        query RetiredParent {
          items: retired { kind: __typename ... on Book { wrong left nested { ... on Alpha { a aa } ... on Beta { b } } } ... on Film { kept must seen right nested { ... on Alpha { a aa } ... on Beta { b } } } }
          other
        }
        """;

    private const string RetiredParentConflictingDocument =
        """
        query RetiredParentConflicting {
          items: retiredConflicting { kind: __typename ... on Book { wrong left nested { ... on Alpha { a aa } ... on Beta { b } } } ... on Film { kept must seen right nested { ... on Alpha { a aa } ... on Beta { b } } } }
          other
        }
        """;

    private const string OriginReplyOrdered =
        """
        {"data":{"items":[{"__typename":"Film","kind":"Film","id":"F0"},{"__typename":"Film","kind":"Film","id":"F1"}],"other":7}}
        """;

    private const string OriginReplyReversed =
        """
        {"data":{"items":[{"__typename":"Film","kind":"Film","id":"R0"},{"__typename":"Film","kind":"Film","id":"R1"}],"other":7}}
        """;

    private const string OriginReplyRetired =
        """
        {"data":{"items":[{"__typename":"Film","kind":"Film","id":"T0"},{"__typename":"Film","kind":"Film","id":"T1"}],"other":7}}
        """;

    private const string OriginReplyRetiredConflicting =
        """
        {"data":{"items":[{"__typename":"Film","kind":"Film","id":"U0"},{"__typename":"Film","kind":"Film","id":"U1"}],"other":7}}
        """;

    private const string InvalidatorReplyKept =
        """
        {"data":{"_entities":[{"kept":"kept"},{"kept":"kept"}]},"errors":[{"message":"impossible Book error","path":["_entities",0,"wrong"]}]}
        """;

    private const string InvalidatorReplyRetired =
        """
        {"data":{"_entities":[null,{"kept":"kept","must":"must"}]},"errors":[{"message":"parent retired","path":["_entities",0,"must"]}]}
        """;

    private const string LateReplyOrdered =
        """
        {"data":{"_entities":[null,{"__typename":"Film","right":"right","nested":[null]}]},"errors":[{"message":"late right failed","path":["_entities",0,"right"]},{"message":"late a failed","path":["_entities",0,"nested",0,"a"]},{"message":"late second failed","path":["_entities",0,"nested",0,"aa"]},{"message":"independent ordinal failed","path":["_entities",0,"nested",1,"a"]},{"message":"other association failed","path":["_entities",1,"nested",0,"a"]}]}
        """;

    private const string LateReplyReversed =
        """
        {"data":{"_entities":[null,{"__typename":"Film","right":"right","nested":[null]}]},"errors":[{"message":"other association failed","path":["_entities",1,"nested",0,"a"]},{"message":"independent ordinal failed","path":["_entities",0,"nested",1,"a"]},{"message":"late second failed","path":["_entities",0,"nested",0,"aa"]},{"message":"late a failed","path":["_entities",0,"nested",0,"a"]},{"message":"late right failed","path":["_entities",0,"right"]}]}
        """;

    private const string LateReplyConflicting =
        """
        {"data":{"_entities":[null,{"__typename":"Film","right":"right","nested":[null]}]},"errors":[{"message":"late right failed","path":["_entities",0,"right"]},{"message":"late a failed","path":["_entities",0,"nested",0,"a"]},{"message":"late second failed","path":["_entities",0,"nested",0,"b"]},{"message":"independent ordinal failed","path":["_entities",0,"nested",1,"a"]},{"message":"other association failed","path":["_entities",1,"nested",0,"a"]},{"message":"impossible same-ancestor left","path":["_entities",0,"left"]}]}
        """;

    [Fact]
    public async Task LateOrdered_Should_ReportErrorsAtTheirOwnPaths_When_LateNulledTheRow()
    {
        // arrange
        await using var gateway = await ComposeAsync(
            OriginReplyOrdered,
            InvalidatorReplyKept,
            LateReplyOrdered);

        // act
        var result = await ExecuteAsync(gateway, LateOrderedDocument);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "late a failed",
                  "path": [
                    "items",
                    0,
                    "nested",
                    0,
                    "a"
                  ]
                },
                {
                  "message": "late second failed",
                  "path": [
                    "items",
                    0,
                    "nested",
                    0,
                    "aa"
                  ]
                },
                {
                  "message": "independent ordinal failed",
                  "path": [
                    "items",
                    0,
                    "nested",
                    1,
                    "a"
                  ]
                },
                {
                  "message": "late right failed",
                  "path": [
                    "items",
                    0,
                    "right"
                  ]
                },
                {
                  "message": "other association failed",
                  "path": [
                    "items",
                    1,
                    "nested",
                    0,
                    "a"
                  ]
                }
              ],
              "data": {
                "items": [
                  {
                    "kind": "Film",
                    "kept": "kept",
                    "right": null,
                    "nested": null
                  },
                  {
                    "kind": "Film",
                    "kept": "kept",
                    "right": "right",
                    "nested": [
                      null
                    ]
                  }
                ],
                "other": 7
              }
            }
            """);
    }

    [Fact]
    public async Task LateReversed_Should_ReportErrorsAtTheirOwnPaths_When_LateNulledTheRowWithReversedErrors()
    {
        // arrange
        await using var gateway = await ComposeAsync(
            OriginReplyReversed,
            InvalidatorReplyKept,
            LateReplyReversed);

        // act
        var result = await ExecuteAsync(gateway, LateReversedDocument);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "late a failed",
                  "path": [
                    "items",
                    0,
                    "nested",
                    0,
                    "a"
                  ]
                },
                {
                  "message": "late second failed",
                  "path": [
                    "items",
                    0,
                    "nested",
                    0,
                    "aa"
                  ]
                },
                {
                  "message": "independent ordinal failed",
                  "path": [
                    "items",
                    0,
                    "nested",
                    1,
                    "a"
                  ]
                },
                {
                  "message": "late right failed",
                  "path": [
                    "items",
                    0,
                    "right"
                  ]
                },
                {
                  "message": "other association failed",
                  "path": [
                    "items",
                    1,
                    "nested",
                    0,
                    "a"
                  ]
                }
              ],
              "data": {
                "items": [
                  {
                    "kind": "Film",
                    "kept": "kept",
                    "right": null,
                    "nested": null
                  },
                  {
                    "kind": "Film",
                    "kept": "kept",
                    "right": "right",
                    "nested": [
                      null
                    ]
                  }
                ],
                "other": 7
              }
            }
            """);
    }

    [Fact]
    public async Task RetiredParent_Should_WithholdLateReports_When_InvalidatorRetiredTheRow()
    {
        // arrange
        await using var gateway = await ComposeRetiredAsync(
            OriginReplyRetired,
            InvalidatorReplyRetired,
            LateReplyOrdered);

        // act
        var result = await ExecuteAsync(gateway, RetiredParentDocument);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "parent retired",
                  "path": [
                    "items",
                    0,
                    "must"
                  ]
                },
                {
                  "message": "other association failed",
                  "path": [
                    "items",
                    1,
                    "nested",
                    0,
                    "a"
                  ]
                }
              ],
              "data": {
                "items": [
                  null,
                  {
                    "kind": "Film",
                    "kept": "kept",
                    "must": "must",
                    "seen": "seen",
                    "right": "right",
                    "nested": [
                      null
                    ]
                  }
                ],
                "other": 7
              }
            }
            """);
    }

    [Fact]
    public async Task RetiredParentConflicting_Should_WithholdLateReports_When_TheirReportsConflict()
    {
        // arrange
        await using var gateway = await ComposeRetiredAsync(
            OriginReplyRetiredConflicting,
            InvalidatorReplyRetired,
            LateReplyConflicting);

        // act
        var result = await ExecuteAsync(gateway, RetiredParentConflictingDocument);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "parent retired",
                  "path": [
                    "items",
                    0,
                    "must"
                  ]
                },
                {
                  "message": "other association failed",
                  "path": [
                    "items",
                    1,
                    "nested",
                    0,
                    "a"
                  ]
                }
              ],
              "data": {
                "items": [
                  null,
                  {
                    "kind": "Film",
                    "kept": "kept",
                    "must": "must",
                    "seen": "seen",
                    "right": "right",
                    "nested": [
                      null
                    ]
                  }
                ],
                "other": 7
              }
            }
            """);
    }

    private static Task<FusionGateway> ComposeAsync(
        string originReply,
        string invalidatorReply,
        string lateReply)
    {
        // late answers 150 ms after the invalidator, as in the bench fixture.
        var invalidatorAnswered = new ManualResetEventSlim();

        return FusionGatewayBuilder.ComposeAsync(
            ("origin", () => ScriptedSubgraph.BuildAsync(
                "origin",
                OriginSdl,
                _ => ScriptedReply.Json(originReply))),
            ("invalidator", () => ScriptedSubgraph.BuildAsync(
                "invalidator",
                InvalidatorSdl,
                _ =>
                {
                    invalidatorAnswered.Set();
                    return ScriptedReply.Json(invalidatorReply);
                })),
            ("late", () => ScriptedSubgraph.BuildAsync(
                "late",
                LateSdl,
                _ =>
                {
                    invalidatorAnswered.Wait(TimeSpan.FromSeconds(30));
                    Thread.Sleep(150);
                    return ScriptedReply.Json(lateReply);
                })));
    }

    private static Task<FusionGateway> ComposeRetiredAsync(
        string originReply,
        string invalidatorReply,
        string lateReply)
    {
        // probe @requires what invalidator answers, so the gateway sends it only after
        // merging invalidator, and late answers after probe has been asked.
        var probeAsked = new ManualResetEventSlim();

        return FusionGatewayBuilder.ComposeAsync(
            ("origin", () => ScriptedSubgraph.BuildAsync(
                "origin",
                OriginSdl,
                _ => ScriptedReply.Json(originReply))),
            ("invalidator", () => ScriptedSubgraph.BuildAsync(
                "invalidator",
                InvalidatorSdl,
                _ => ScriptedReply.Json(invalidatorReply))),
            ("probe", () => ScriptedSubgraph.BuildAsync(
                "probe",
                ProbeSdl,
                request =>
                {
                    probeAsked.Set();
                    return ScriptedReply.Json(ProbeReply(request));
                })),
            ("late", () => ScriptedSubgraph.BuildAsync(
                "late",
                LateSdl,
                _ =>
                {
                    if (!probeAsked.Wait(TimeSpan.FromSeconds(30)))
                    {
                        throw new TimeoutException("The gateway never asked probe.");
                    }

                    return ScriptedReply.Json(lateReply);
                })));
    }

    private static string ProbeReply(ScriptedRequest request)
    {
        var count = request.Variables!.Value.GetProperty("representations").GetArrayLength();
        var entities = string.Join(",", Enumerable.Repeat("{\"seen\":\"seen\"}", count));

        return $"{{\"data\":{{\"_entities\":[{entities}]}}}}";
    }

    private static async Task<IExecutionResult> ExecuteAsync(FusionGateway gateway, string document)
        => await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument(document).Build(),
            TestContext.Current.CancellationToken);
}
