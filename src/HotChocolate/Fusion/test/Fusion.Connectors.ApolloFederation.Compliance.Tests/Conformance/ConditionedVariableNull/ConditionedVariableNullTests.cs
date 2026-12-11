using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.ConditionedVariableNull;

[Trait("Category", "Conformance")]
public sealed class ConditionedVariableNullTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          shop: Shop
          products: [Product]
        }

        type Shop {
          name: String
          motto: String
        }

        type Product @key(fields: "id") {
          id: ID!
          name: String
        }
        """;

    private const string NonNullShopSdl =
        """
        type Query {
          outer: Outer
          other: String
        }

        type Outer {
          shop: Shop!
        }

        type Shop {
          name: String
          motto: String
        }
        """;

    private const string NonNullShopReply =
        """
        {"data":{"outer":{"shop":{"name":"Corner","motto":"Fresh"}},"other":"kept"}}
        """;

    private const string ReviewsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "id") {
          id: ID!
          summary: Summary
        }

        type Summary {
          stars: Int
          text: String
        }
        """;

    private const string CatalogReply =
        """
        {"data":{"shop":{"name":"Corner","motto":"Fresh"},"products":[{"id":"P1"},{"id":"P2"},{"id":"P3"}]}}
        """;

    private const string ReviewsReply =
        """
        {"data":{"_entities":[{"summary":{"stars":4,"text":"good"}},{"summary":null},{"summary":{"stars":2,"text":"fair"}}]}}
        """;

    private const string MutationSdl =
        """
        type Query {
          shop: Shop
        }

        type Mutation {
          updateShop: Shop
        }

        type Shop {
          name: String
        }
        """;

    [Fact]
    public async Task RootInclude_Should_ReturnNullDataWithPathlessError_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query RootInclude($v: Boolean = true) { shop @include(if: $v) { name } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null."
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task RootSkip_Should_ReturnNullDataWithPathlessError_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query RootSkip($v: Boolean = true) { shop @skip(if: $v) { name } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@skip\" must not be null."
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task RootSibling_Should_ReturnNullDataWithPathlessError_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query RootSibling($v: Boolean = true) { shop @include(if: $v) { name } products { id } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null."
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task FieldInclude_Should_NullTheEnclosingObject_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query FieldInclude($v: Boolean = true) { shop { name @include(if: $v) motto } products { id } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "shop"
                  ]
                }
              ],
              "data": {
                "shop": null,
                "products": [
                  {
                    "id": "P1"
                  },
                  {
                    "id": "P2"
                  },
                  {
                    "id": "P3"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task FieldSkip_Should_NullTheEnclosingObject_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query FieldSkip($v: Boolean = true) { shop { name @skip(if: $v) motto } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@skip\" must not be null.",
                  "path": [
                    "shop"
                  ]
                }
              ],
              "data": {
                "shop": null
              }
            }
            """);
    }

    [Fact]
    public async Task FragmentInclude_Should_NullTheEnclosingObject_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query FragmentInclude($v: Boolean = true) { shop { ... @include(if: $v) { name } motto } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "shop"
                  ]
                }
              ],
              "data": {
                "shop": null
              }
            }
            """);
    }

    [Fact]
    public async Task EntityInclude_Should_NullEachItem_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query EntityInclude($v: Boolean = true) { products { id summary @include(if: $v) { stars } } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "products",
                    0
                  ]
                },
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "products",
                    1
                  ]
                },
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "products",
                    2
                  ]
                }
              ],
              "data": {
                "products": [
                  null,
                  null,
                  null
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task EntitySkip_Should_NullEachItem_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query EntitySkip($v: Boolean = true) { products { id summary @skip(if: $v) { stars } } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@skip\" must not be null.",
                  "path": [
                    "products",
                    0
                  ]
                },
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@skip\" must not be null.",
                  "path": [
                    "products",
                    1
                  ]
                },
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@skip\" must not be null.",
                  "path": [
                    "products",
                    2
                  ]
                }
              ],
              "data": {
                "products": [
                  null,
                  null,
                  null
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task EntityNested_Should_NullOnlyPresentSummaries_When_ConditionVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query NestedEntity($v: Boolean = true) { products { id summary { stars @include(if: $v) text } } }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "products",
                    0,
                    "summary"
                  ]
                },
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "products",
                    2,
                    "summary"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "id": "P1",
                    "summary": null
                  },
                  {
                    "id": "P2",
                    "summary": null
                  },
                  {
                    "id": "P3",
                    "summary": null
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task OmittedInclude_Should_UseTheDefault_When_ConditionVariableIsOmitted()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query RootInclude($v: Boolean = true) { shop @include(if: $v) { name } }",
            "{}");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "shop": {
                  "name": "Corner"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task FieldInclude_Should_SendTheExcludingBooleanToTheSource_When_ConditionVariableIsNull()
    {
        // arrange
        string? sourceVariables = null;

        await using var gateway = await ComposeAsync(request =>
        {
            sourceVariables = request.Variables?.GetRawText();
            return ScriptedReply.Json(CatalogReply);
        });

        // act
        await ExecuteAsync(
            gateway,
            "query FieldInclude($v: Boolean = true) { shop { name @include(if: $v) motto } }",
            """{"v":null}""");

        // assert
        Assert.Equal("""{"v":false}""", sourceVariables);
    }

    [Fact]
    public async Task FieldInclude_Should_NullTheNullableParent_When_EnclosingObjectIsNonNull()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                NonNullShopSdl,
                _ => ScriptedReply.Json(NonNullShopReply))));

        // act
        var result = await ExecuteAsync(
            gateway,
            "query NonNullShop($v: Boolean = true) { outer { shop { name @include(if: $v) motto } } other }",
            """{"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "outer",
                    "shop"
                  ]
                }
              ],
              "data": {
                "outer": null,
                "other": "kept"
              }
            }
            """);
    }

    [Fact]
    public async Task FragmentInclude_Should_RaiseNothing_When_FragmentIsExcludedByFalseCondition()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query ExcludedFragment($a: Boolean = true, $v: Boolean = true) { shop { ... @include(if: $a) { name @include(if: $v) } motto } }",
            """{"a":false,"v":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "shop": {
                  "motto": "Fresh"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task FieldSkip_Should_RaiseNothing_When_SkipIsTrueAndIncludeVariableIsNull()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query SkipFirst($s: Boolean = false, $v: Boolean = true, $w: Boolean = true) { shop { name @skip(if: $s) @include(if: $v) motto } products { id @include(if: $w) } }",
            """{"s":true,"v":null,"w":null}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$w\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "products",
                    0
                  ]
                },
                {
                  "message": "Variable \"$w\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "products",
                    1
                  ]
                },
                {
                  "message": "Variable \"$w\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "products",
                    2
                  ]
                }
              ],
              "data": {
                "shop": {
                  "motto": "Fresh"
                },
                "products": [
                  null,
                  null,
                  null
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task RootMutationInclude_Should_NotExecuteSourceRequests_When_ConditionVariableIsNull()
    {
        // arrange
        var callCount = 0;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                MutationSdl,
                _ =>
                {
                    callCount++;
                    return ScriptedReply.Json("""{"data":{"updateShop":{"name":"Corner"}}}""");
                })));

        // act
        var result = await ExecuteAsync(
            gateway,
            "mutation UpdateShop($v: Boolean = true) { updateShop @include(if: $v) { name } }",
            """{"v":null}""");

        // assert
        Assert.Equal(0, callCount);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null."
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task FragmentInclude_Should_NullEnclosingObject_When_OuterFragmentIsNullAndInnerFieldIsFalse()
    {
        // arrange
        await using var gateway = await ComposeAsync();

        // act
        var result = await ExecuteAsync(
            gateway,
            "query NestedFragment($v: Boolean = true, $w: Boolean = true) { shop { ... @include(if: $v) { name @include(if: $w) } motto } }",
            """{"v":null,"w":false}""");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "shop"
                  ]
                }
              ],
              "data": {
                "shop": null
              }
            }
            """);
    }

    [Fact]
    public async Task FieldSkip_Should_SkipCrossSubgraphLookupWithoutError_When_SkipIsTrueAndIncludeVariableIsNull()
    {
        // arrange
        var reviewsCallCount = 0;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("reviews", () => ScriptedSubgraph.BuildAsync(
                "reviews",
                ReviewsSdl,
                _ =>
                {
                    reviewsCallCount++;
                    return ScriptedReply.Json(ReviewsReply);
                })));

        // act
        var result = await ExecuteAsync(
            gateway,
            "query SkipLookup($z: Boolean = false, $a: Boolean = true) { products { id summary @skip(if: $z) @include(if: $a) { stars } } }",
            """{"z":true,"a":null}""");

        // assert
        Assert.Equal(0, reviewsCallCount);
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "id": "P1"
                  },
                  {
                    "id": "P2"
                  },
                  {
                    "id": "P3"
                  }
                ]
              }
            }
            """);
    }

    private static Task<FusionGateway> ComposeAsync(
        Func<ScriptedRequest, ScriptedReply>? catalog = null)
        => FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                catalog ?? (_ => ScriptedReply.Json(CatalogReply)))),
            ("reviews", () => ScriptedSubgraph.BuildAsync(
                "reviews",
                ReviewsSdl,
                _ => ScriptedReply.Json(ReviewsReply))));

    private static async Task<IExecutionResult> ExecuteAsync(
        FusionGateway gateway,
        string document,
        string variables)
        => await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(document)
                .SetVariableValues(variables)
                .Build(),
            TestContext.Current.CancellationToken);
}
