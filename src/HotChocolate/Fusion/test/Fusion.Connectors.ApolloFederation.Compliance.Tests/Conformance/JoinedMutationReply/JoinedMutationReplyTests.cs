using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.JoinedMutationReply;

[Trait("Category", "Conformance")]
public sealed class JoinedMutationReplyTests
{
    private const string LedgerSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          total(account: ID!): Int
        }

        type Mutation {
          post(account: ID!, amount: Int!, memo: String): Posting
          postStrict(account: ID!, amount: Int!, memo: String): Posting!
        }

        type Posting {
          total: Int
        }
        """;

    private const string JournalSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Mutation {
          note(account: ID!): Note
        }

        type Note {
          seen: Int
        }
        """;

    private const string PathlessReply =
        """
        {"data":null,"errors":[{"message":"ledger: the request failed"}]}
        """;

    [Fact]
    public async Task Pathless_Should_LocateErrorAtTheRoot_When_ReplyHasNoData()
    {
        // arrange
        await using var gateway = await ComposeAsync(
            request => LedgerReply(request, "pathless"),
            _ => throw new InvalidOperationException("journal must not be called."));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    mutation Pathless {
                      a: post(account: "pathless", amount: 1, memo: "pathless-a") {
                        total
                      }
                      b: post(account: "pathless", amount: 10, memo: "pathless-b") {
                        total
                      }
                      c: post(account: "pathless", amount: 100, memo: "pathless-c") {
                        total
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
        """
            {
              "errors": [
                {
                  "message": "ledger: the request failed",
                  "path": [
                    "a"
                  ]
                }
              ],
              "data": {
                "a": null,
                "b": {
                  "total": 11
                },
                "c": {
                  "total": 111
                }
              }
            }
        """);
    }

    [Fact]
    public async Task PathlessThenNote_Should_LocateErrorAtTheRootAndRunNote_When_ReplyHasNoData()
    {
        // arrange
        await using var gateway = await ComposeAsync(
            request => LedgerReply(request, "pathless-note"),
            _ => ScriptedReply.Json(
                """
                {"data":{"d":{"seen":111}}}
                """));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    mutation PathlessThenNote {
                      a: post(account: "pathless-note", amount: 1, memo: "pathless-note-a") {
                        total
                      }
                      b: post(account: "pathless-note", amount: 10, memo: "pathless-note-b") {
                        total
                      }
                      c: post(account: "pathless-note", amount: 100, memo: "pathless-note-c") {
                        total
                      }
                      d: note(account: "pathless-note") {
                        seen
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
        """
            {
              "errors": [
                {
                  "message": "ledger: the request failed",
                  "path": [
                    "a"
                  ]
                }
              ],
              "data": {
                "a": null,
                "b": {
                  "total": 11
                },
                "c": {
                  "total": 111
                },
                "d": {
                  "seen": 111
                }
              }
            }
        """);
    }

    [Fact]
    public async Task PathlessStrict_Should_LocateErrorAtTheRoot_When_ReplyHasNoData()
    {
        // arrange
        await using var gateway = await ComposeAsync(
            request => LedgerReply(request, "pathless-strict"),
            _ => throw new InvalidOperationException("journal must not be called."));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    mutation PathlessStrict {
                      a: postStrict(account: "pathless-strict", amount: 1, memo: "pathless-strict-a") {
                        total
                      }
                      b: postStrict(account: "pathless-strict", amount: 10, memo: "pathless-strict-b") {
                        total
                      }
                      c: postStrict(account: "pathless-strict", amount: 100, memo: "pathless-strict-c") {
                        total
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
        """
            {
              "errors": [
                {
                  "message": "ledger: the request failed",
                  "path": [
                    "a"
                  ]
                }
              ],
              "data": null
            }
        """);
    }

    [Fact]
    public async Task PathlessStrictThenNote_Should_LocateErrorAtTheRootAndSkipNote_When_ReplyHasNoData()
    {
        // arrange
        var journalRequests = 0;

        await using var gateway = await ComposeAsync(
            request => LedgerReply(request, "pathless-strict-note"),
            _ =>
            {
                journalRequests++;
                return ScriptedReply.Json(
                    """
                    {"data":{"d":{"seen":111}}}
                    """);
            });

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    mutation PathlessStrictThenNote {
                      a: postStrict(account: "pathless-strict-note", amount: 1, memo: "pathless-strict-note-a") {
                        total
                      }
                      b: postStrict(account: "pathless-strict-note", amount: 10, memo: "pathless-strict-note-b") {
                        total
                      }
                      c: postStrict(account: "pathless-strict-note", amount: 100, memo: "pathless-strict-note-c") {
                        total
                      }
                      d: note(account: "pathless-strict-note") {
                        seen
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(0, journalRequests);
        result.MatchInlineSnapshot(
        """
            {
              "errors": [
                {
                  "message": "ledger: the request failed",
                  "path": [
                    "a"
                  ]
                }
              ],
              "data": null
            }
        """);
    }

    private static ScriptedReply LedgerReply(ScriptedRequest request, string account)
    {
        var query = request.Query ?? string.Empty;

        if (query.Contains($"\"{account}-a\"", StringComparison.Ordinal))
        {
            return ScriptedReply.Json(PathlessReply);
        }

        if (query.Contains($"\"{account}-b\"", StringComparison.Ordinal))
        {
            return ScriptedReply.Json(
                """
                {"data":{"b":{"total":11}}}
                """);
        }

        return ScriptedReply.Json(
            """
            {"data":{"c":{"total":111}}}
            """);
    }

    private static Task<FusionGateway> ComposeAsync(
        Func<ScriptedRequest, ScriptedReply> ledger,
        Func<ScriptedRequest, ScriptedReply> journal)
        => FusionGatewayBuilder.ComposeAsync(
            ("ledger", () => ScriptedSubgraph.BuildAsync("ledger", LedgerSdl, ledger)),
            ("journal", () => ScriptedSubgraph.BuildAsync("journal", JournalSdl, journal)));
}
