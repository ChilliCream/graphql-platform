using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.InterfaceObjectHolderError;

[Trait("Category", "Conformance")]
public sealed class InterfaceObjectHolderErrorTests
{
    private const string AccountsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        interface Account @key(fields: "id") {
          id: ID!
          name: String
        }

        type Personal implements Account @key(fields: "id") {
          id: ID!
          name: String
        }
        """;

    private const string LedgerSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@interfaceObject"])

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

    [Fact]
    public async Task Typename_Should_NullTheAccount_When_TypeLookupFails()
    {
        // arrange
        const string ledgerReply =
            """
            {"data":{"rows":[{"account":{"id":"a1","balance":10}},{"account":{"id":"a2","balance":20}},{"account":{"id":"a3","balance":30}}]}}
            """;

        const string accountsReply =
            """
            {"errors":[{"message":"accounts cannot resolve account a3","locations":[{"line":1,"column":37}],"path":["_entities",2],"extensions":{"code":"ACCOUNT_UNAVAILABLE"}}],"data":{"_entities":[{"__typename":"Personal"},{"__typename":"Personal"},null]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("accounts", () => ScriptedSubgraph.BuildAsync(
                "accounts",
                AccountsSdl,
                _ => ScriptedReply.Json(accountsReply))),
            ("ledger", () => ScriptedSubgraph.BuildAsync(
                "ledger",
                LedgerSdl,
                _ => ScriptedReply.Json(ledgerReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query Typename {
                      rows {
                        account {
                          __typename
                          id
                          balance
                        }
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
                  "message": "accounts cannot resolve account a3",
                  "path": [
                    "rows",
                    2,
                    "account"
                  ],
                  "extensions": {
                    "code": "ACCOUNT_UNAVAILABLE"
                  }
                }
              ],
              "data": {
                "rows": [
                  {
                    "account": {
                      "__typename": "Personal",
                      "id": "a1",
                      "balance": 10
                    }
                  },
                  {
                    "account": {
                      "__typename": "Personal",
                      "id": "a2",
                      "balance": 20
                    }
                  },
                  {
                    "account": null
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Typename_Should_NullTheAccountWithError_When_TypeLookupReturnsNullWithoutError()
    {
        // arrange
        const string ledgerReply =
            """
            {"data":{"rows":[{"account":{"id":"a1","balance":10}},{"account":{"id":"a2","balance":20}},{"account":{"id":"a3","balance":30}}]}}
            """;

        const string accountsReply =
            """
            {"data":{"_entities":[{"__typename":"Personal"},{"__typename":"Personal"},null]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("accounts", () => ScriptedSubgraph.BuildAsync(
                "accounts",
                AccountsSdl,
                _ => ScriptedReply.Json(accountsReply))),
            ("ledger", () => ScriptedSubgraph.BuildAsync(
                "ledger",
                LedgerSdl,
                _ => ScriptedReply.Json(ledgerReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query Typename {
                      rows {
                        account {
                          __typename
                          id
                          balance
                        }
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
                  "message": "Cannot resolve the runtime type of the abstract type 'Account'.",
                  "path": [
                    "rows",
                    2,
                    "account"
                  ]
                }
              ],
              "data": {
                "rows": [
                  {
                    "account": {
                      "__typename": "Personal",
                      "id": "a1",
                      "balance": 10
                    }
                  },
                  {
                    "account": {
                      "__typename": "Personal",
                      "id": "a2",
                      "balance": 20
                    }
                  },
                  {
                    "account": null
                  }
                ]
              }
            }
            """);
    }
}
