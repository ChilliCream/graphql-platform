using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HotChocolate.Caching.Memory;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Rewriters;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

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
          stores: [Store]
        }

        type Mutation {
          updateShop(name: String!): Shop
        }

        type Shop {
          name: String
          motto(flag: Boolean): String
        }

        interface Store {
          name: String
          related: Store
        }

        type Grocery implements Store {
          name: String
          related: Store
        }

        type Bookstore implements Store {
          name: String
          related: Store
        }

        type Product @key(fields: "id") {
          id: ID!
          name: String
        }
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

    private const string ProductsReply =
        """
        {"data":{"products":[{"id":"P1"},{"id":"P2"},{"id":"P3"}]}}
        """;

    private const string SummaryStarsReply =
        """
        {"data":{"_entities":[{"summary":{"stars":4}},{"summary":null},{"summary":{"stars":2}}]}}
        """;

    [Fact]
    public async Task FieldInclude_Should_NullTheParentWithAnError_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query FieldInclude($v: Boolean = true) {
              shop {
                name @include(if: $v)
                motto
              }
            }
            """;

        await using var gateway = await ComposeAsync(
            """
            {"data":{"shop":{"motto":"Fresh"}}}
            """);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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
    public async Task FieldSkip_Should_NullTheParentWithAnError_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query FieldSkip($v: Boolean = true) {
              shop {
                name @skip(if: $v)
                motto
              }
            }
            """;

        var catalogRequests = new ConcurrentQueue<ScriptedRequest>();
        var reviewsRequests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """
            {"data":{"shop":{"motto":"Fresh"}}}
            """, catalogRequests: catalogRequests, reviewsRequests: reviewsRequests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        var request = Assert.Single(catalogRequests);
        Assert.True(request.Variables!.Value.GetProperty("v").GetBoolean());
        Assert.Empty(reviewsRequests);

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Argument \"@skip(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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
    public async Task FragmentInclude_Should_NullTheParentWithAnError_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query FragmentInclude($v: Boolean = true) {
              shop {
                ... @include(if: $v) {
                  name
                }
                motto
              }
            }
            """;

        await using var gateway = await ComposeAsync(
            """
            {"data":{"shop":{"motto":"Fresh"}}}
            """);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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
    public async Task EntityInclude_Should_NullTheItemsWithErrors_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query EntityInclude($v: Boolean = true) {
              products {
                id
                summary @include(if: $v) {
                  stars
                }
              }
            }
            """;

        var catalogRequests = new ConcurrentQueue<ScriptedRequest>();
        var reviewsRequests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(ProductsReply, SummaryStarsReply, catalogRequests, reviewsRequests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        Assert.Single(catalogRequests);
        Assert.Empty(reviewsRequests);

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                  {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "products",
                    0
                  ]
                  },
                  {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "products",
                    1
                  ]
                  },
                  {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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
    public async Task EntitySkip_Should_NullTheItemsWithErrors_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query EntitySkip($v: Boolean = true) {
              products {
                id
                summary @skip(if: $v) {
                  stars
                }
              }
            }
            """;

        var catalogRequests = new ConcurrentQueue<ScriptedRequest>();
        var reviewsRequests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(ProductsReply, SummaryStarsReply, catalogRequests, reviewsRequests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        Assert.Single(catalogRequests);
        Assert.Empty(reviewsRequests);

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                  {
                  "message": "Argument \"@skip(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "products",
                    0
                  ]
                  },
                  {
                  "message": "Argument \"@skip(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "products",
                    1
                  ]
                  },
                  {
                  "message": "Argument \"@skip(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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
    public async Task EntityNested_Should_NullTheNonNullSummariesWithErrors_When_VariableIsExplicitNull()
    {
        // arrange
        const string document =
            """
            query NestedEntity($v: Boolean = true) {
              products {
                id
                summary {
                  stars @include(if: $v)
                  text
                }
              }
            }
            """;

        var catalogRequests = new ConcurrentQueue<ScriptedRequest>();
        var reviewsRequests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            ProductsReply,
            """
            {"data":{"_entities":[{"summary":{"text":"good"}},{"summary":null},{"summary":{"text":"fair"}}]}}
            """, catalogRequests: catalogRequests, reviewsRequests: reviewsRequests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        Assert.Single(catalogRequests);
        var request = Assert.Single(reviewsRequests);
        var variables = request.Variables!.Value;
        Assert.False(variables.GetProperty("v").GetBoolean());
        variables.GetProperty("representations").GetRawText().MatchInlineSnapshot(
            """[{"__typename":"Product","id":"P1"},{"__typename":"Product","id":"P2"},{"__typename":"Product","id":"P3"}]""");

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "products",
                    0,
                    "summary"
                  ]
                },
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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
    public async Task FieldInclude_Should_NotRaise_When_SkipExcludesTheSelection()
    {
        // arrange
        const string document = """
            query SkipFirst($v: Boolean = true, $skip: Boolean! = true) {
              shop {
                motto
                name @skip(if: $skip) @include(if: $v)
              }
            }
            """;
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"shop":{"motto":"Fresh"}}}""", catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        var request = Assert.Single(requests);
        Assert.False(request.Variables!.Value.GetProperty("v").GetBoolean());
        result.MatchInlineSnapshot("""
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
    public async Task FieldConditions_Should_RaiseOnce_When_TwoVariablesAreExplicitNull()
    {
        // arrange
        const string document = """
            query TwoConditions($v: Boolean = true, $w: Boolean = true) {
              shop {
                name @include(if: $v)
                motto @skip(if: $w)
              }
            }
            """;
        await using var gateway = await ComposeAsync("""{"data":{"shop":{}}}""");
        var variables = new Dictionary<string, object?> { ["v"] = null, ["w"] = null };

        // act
        var response = await ExecuteAsync(gateway, document, variables);

        // assert
        using var result = JsonDocument.Parse(response.ToJson());
        var error = Assert.Single(result.RootElement.GetProperty("errors").EnumerateArray());
        Assert.Equal("shop", Assert.Single(error.GetProperty("path").EnumerateArray()).GetString());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("data").GetProperty("shop").ValueKind);
    }

    [Theory]
    [InlineData("query RootInclude($v: Boolean = true) { shop @include(if: $v) { name } }", "include")]
    [InlineData("query RootSkip($v: Boolean = true) { shop @skip(if: $v) { name } }", "skip")]
    [InlineData("query RootSibling($v: Boolean = true) { shop @include(if: $v) { name } products { id } }", "include")]
    public async Task Root_Should_ReturnPathlessErrorWithoutFetching_When_VariableIsExplicitNull(
        string document,
        string directive)
    {
        // arrange
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"shop":{"name":"Corner"}}}""", catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        Assert.Empty(requests);
        result.MatchInlineSnapshot($$"""
            {
              "errors": [
                {
                  "message": "Argument \"@{{directive}}(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null."
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task RootInclude_Should_KeepTheField_When_VariableIsOmitted()
    {
        // arrange
        const string document = "query RootInclude($v: Boolean = true) { shop @include(if: $v) { name } }";
        await using var gateway = await ComposeAsync("""{"data":{"shop":{"name":"Corner"}}}""");

        // act
        var result = await ExecuteAsync(gateway, document, new Dictionary<string, object?>());

        // assert
        result.MatchInlineSnapshot("""
            {
              "data": {
                "shop": {
                  "name": "Corner"
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("false", "true", "true")]
    [InlineData("true", "false", "false")]
    [InlineData("true", null, "true")]
    [InlineData("true", "null", "false")]
    public async Task MixedCondition_Should_ForwardSeparateValues_When_ArgumentAlsoUsesVariable(
        string defaultValue,
        string? explicitValue,
        string conditionValue)
    {
        // arrange
        var document = $$"""
            query MixedCondition($v: Boolean = {{defaultValue}}) {
              shop {
                motto(flag: $v)
                name @include(if: $v)
              }
            }
            """;
        var variables = new Dictionary<string, object?>();
        if (explicitValue is not null)
        {
            variables.Add("v", explicitValue == "null" ? null : bool.Parse(explicitValue));
        }

        var requests = new ConcurrentQueue<ScriptedRequest>();
        var reply = conditionValue == "true"
            ? """{"data":{"shop":{"motto":"Fresh","name":"Corner"}}}"""
            : """{"data":{"shop":{"motto":"Fresh"}}}""";
        await using var gateway = await ComposeAsync(reply, catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document, variables);

        // assert
        var request = Assert.Single(requests);
        Assert.Equal(
            $$"""{"v":{{explicitValue ?? defaultValue}},"__fusion_condition_0_v":{{conditionValue}}}""",
            request.Variables?.GetRawText());
        Assert.Equal(
            $"($v: Boolean = {defaultValue}, $__fusion_condition_0_v: Boolean = {defaultValue}) {{ shop {{ motto(flag: $v) name @include(if: $__fusion_condition_0_v) }} }}",
            request.Query![request.Query!.IndexOf('(')..]);

        if (explicitValue == "null")
        {
            result.MatchInlineSnapshot("""
                {
                  "errors": [
                    {
                      "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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
    }

    [Fact]
    public async Task DuplicateConditionedField_Should_NullTheParentWithAnError_When_VariableIsExplicitNull()
    {
        // arrange
        const string document = "query Duplicate($v: Boolean = true) { shop { name @include(if: $v) name } }";
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"shop":{"name":"Corner"}}}""", catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        var request = Assert.Single(requests);
        Assert.Equal("{ shop { name } }", request.Query![request.Query!.IndexOf('{')..]);
        result.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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
    public async Task ContradictoryNestedConditions_Should_NullTheParentWithAnError_When_VariableIsExplicitNull()
    {
        // arrange
        const string document = """
            query Contradictory($v: Boolean = true) {
              shop { ... @include(if: $v) { name @skip(if: $v) } motto }
            }
            """;
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"shop":{"motto":"Fresh"}}}""", catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        var request = Assert.Single(requests);
        Assert.Equal("{ shop { motto } }", request.Query![request.Query!.IndexOf('{')..]);
        result.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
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

    [Theory]
    [InlineData("second: updateShop(name: \"Second\") { name } second: updateShop(name: \"Second\") @include(if: $v) { name }")]
    [InlineData("... @include(if: $v) { omitted: updateShop(name: \"Omitted\") @skip(if: $v) { name } } second: updateShop(name: \"Second\") { name }")]
    [InlineData("... @include(if: $v) { ... @skip(if: $v) { omitted: updateShop(name: \"Omitted\") { name } } } second: updateShop(name: \"Second\") { name }")]
    [InlineData("omitted: updateShop(name: \"Omitted\") @include(if: false) @skip(if: $v) { name }", "skip")]
    public async Task ErasedMutationCondition_Should_RejectBeforeDispatch_When_VariableIsNull(
        string selections,
        string directive = "include")
    {
        // arrange
        var document = $$"""
            mutation Erased($v: Boolean = true) { first: updateShop(name: "First") { name } {{selections}} }
            """;
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync("""{"data":{}}""", catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        Assert.Empty(requests);
        result.MatchInlineSnapshot($$"""
            {
              "errors": [
                {
                  "message": "Argument \"@{{directive}}(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null."
                }
              ],
              "data": null
            }
            """);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ErasedMutationCondition_Should_DispatchInSerialOrder_When_VariableIsValid(bool? value)
    {
        // arrange
        const string document = """
            mutation Erased($v: Boolean = true) {
              first: updateShop(name: "First") { name }
              ... @include(if: $v) { omitted: updateShop(name: "Omitted") @skip(if: $v) { name } }
              second: updateShop(name: "Second") { name }
              second: updateShop(name: "Second") @include(if: $v) { name }
            }
            """;
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"first":{"name":"First"},"second":{"name":"Second"}}}""", catalogRequests: requests);
        var variables = value.HasValue
            ? new Dictionary<string, object?> { ["v"] = value.Value }
            : [];

        // act
        var result = await ExecuteAsync(gateway, document, variables);

        // assert
        Assert.Collection(
            requests,
            r => Assert.Equal("{ first: updateShop(name: \"First\") { name } }", r.Query![r.Query!.IndexOf('{')..]),
            r => Assert.Equal("{ second: updateShop(name: \"Second\") { name } }", r.Query![r.Query!.IndexOf('{')..]));
        result.MatchInlineSnapshot("""
            {
              "data": {
                "first": {
                  "name": "First"
                },
                "second": {
                  "name": "Second"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task ErasedConditions_Should_KeepTheOriginalTypeGuard_When_UsingCachedPlans()
    {
        // arrange
        const string grocery = """
            query Cached($v: Boolean = true) {
              stores { ...GroceryFields ... on Bookstore { name } }
            }
            fragment GroceryFields on Grocery { name @include(if: $v) name }
            """;
        const string bookstore = """
            query Cached($v: Boolean = true) {
              stores { ... on Grocery { name } ...BookstoreFields }
            }
            fragment BookstoreFields on Bookstore { name @include(if: $v) name }
            """;
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"stores":[{"__typename":"Grocery","name":"Market"},{"__typename":"Bookstore","name":"Books"}]}}""",
            catalogRequests: requests);
        var warmup = new Dictionary<string, object?> { ["v"] = true };
        await ExecuteAsync(gateway, grocery, warmup);
        await ExecuteAsync(gateway, bookstore, warmup);

        var groceryPlan = GetCachedPlan(gateway, grocery);
        var bookstorePlan = GetCachedPlan(gateway, bookstore);

        // act
        var groceryResult = await ExecuteAsync(gateway, grocery);
        var bookstoreResult = await ExecuteAsync(gateway, bookstore);

        // assert
        Assert.Same(groceryPlan, GetCachedPlan(gateway, grocery));
        Assert.Same(bookstorePlan, GetCachedPlan(gateway, bookstore));
        Assert.Equal(
            groceryPlan.Operation.Definition.SelectionSet.ToString(),
            bookstorePlan.Operation.Definition.SelectionSet.ToString());
        const string sourceSelections = "{ stores { __typename ... on Grocery { name } ... on Bookstore { name } } }";
        Assert.Equal(4, requests.Count);
        Assert.All(requests, r => Assert.Equal(sourceSelections, r.Query![r.Query!.IndexOf('{')..]));
        groceryResult.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "stores",
                    0
                  ]
                }
              ],
              "data": {
                "stores": [
                  null,
                  {
                    "name": "Books"
                  }
                ]
              }
            }
            """);
        bookstoreResult.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "stores",
                    1
                  ]
                }
              ],
              "data": {
                "stores": [
                  {
                    "name": "Market"
                  },
                  null
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData("name name @skip(if: $v)", "name")]
    [InlineData("name @include(if: false) @skip(if: $v) motto", "motto")]
    public async Task ErasedSkip_Should_NullTheAliasedParent_When_VariableIsNull(string selections, string surviving)
    {
        // arrange
        var document = $"query Erased($v: Boolean = true) {{ location: shop {{ {selections} }} }}";
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"location":{"name":"Corner","motto":"Fresh"}}}""", catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        var request = Assert.Single(requests);
        Assert.Equal($"{{ location: shop {{ {surviving} }} }}", request.Query![request.Query!.IndexOf('{')..]);
        result.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@skip(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "location"
                  ]
                }
              ],
              "data": {
                "location": null
              }
            }
            """);
    }

    [Fact]
    public async Task ErasedInnerCondition_Should_NotReportAnError_When_OuterSelectionIsSkipped()
    {
        // arrange
        const string document = """
            query Erased($v: Boolean = true, $outer: Boolean! = true) {
              shop @skip(if: $outer) { ... @include(if: $v) { name } }
              shop { name }
            }
            """;
        await using var gateway = await ComposeAsync("""{"data":{"shop":{"name":"Corner"}}}""");

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        result.MatchInlineSnapshot("""
            {
              "data": {
                "shop": {
                  "name": "Corner"
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("...GroceryFields @include(if: $v) ...GroceryFields ... on Bookstore { name }", "fragment GroceryFields on Grocery { name }")]
    [InlineData("... on Grocery @include(if: $v) { name } ... on Grocery { name } ... on Bookstore { name }", "")]
    public async Task ErasedFragmentDirective_Should_NullTheObject_When_ItsOwnVariableIsNull(
        string selections,
        string fragments)
    {
        // arrange
        var document = $"query Erased($v: Boolean = true) {{ stores {{ {selections} }} }} {fragments}";
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"stores":[{"__typename":"Grocery","name":"Market"},{"__typename":"Bookstore","name":"Books"}]}}""",
            catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        var request = Assert.Single(requests);
        Assert.Equal(
            "{ stores { __typename ... on Grocery { name } ... on Bookstore { name } } }",
            request.Query![request.Query!.IndexOf('{')..]);
        result.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "stores",
                    0
                  ]
                },
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "stores",
                    1
                  ]
                }
              ],
              "data": {
                "stores": [
                  null,
                  null
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData("shop @include(if: $v) { name } shop { name }")]
    [InlineData("shop { name } shop @include(if: $v) { name }")]
    public async Task ErasedRootCondition_Should_RejectBeforeDispatch_When_VariableIsNull(string selections)
    {
        // arrange
        var document = $"query Erased($v: Boolean = true) {{ {selections} }}";
        var requests = new ConcurrentQueue<ScriptedRequest>();
        await using var gateway = await ComposeAsync(
            """{"data":{"shop":{"name":"Corner"}}}""", catalogRequests: requests);

        // act
        var result = await ExecuteAsync(gateway, document);

        // assert
        Assert.Empty(requests);
        result.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null."
                }
              ],
              "data": null
            }
            """);
    }

    [Theory]
    [InlineData("motto(flag: $flag)", false)]
    [InlineData("motto(flag: $flag) name @include(if: $v)", false)]
    [InlineData("motto(flag: $flag) name @include(if: $v) name", true)]
    public async Task ClientConditionMetadata_Should_TrackOnlyErasedConditionVariables(string selections, bool erased)
    {
        // arrange
        var definitions = selections.Contains("$v", StringComparison.Ordinal)
            ? "$flag: Boolean, $v: Boolean = true"
            : "$flag: Boolean";
        var document = $"query Gate({definitions}) {{ shop {{ {selections} }} }}";
        await using var gateway = await ComposeAsync("""{"data":{"shop":{"motto":"Fresh","name":"Corner"}}}""");

        // act
        await ExecuteAsync(gateway, document, new Dictionary<string, object?> { ["flag"] = null });
        var root = GetCachedPlan(gateway, document).Operation.RootSelectionSet;
        var metadata = typeof(SelectionSet).GetProperty("ClientConditions", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(root);

        // assert
        if (erased)
        {
            var variables = metadata!.GetType()
                .GetProperty("RequestVariables", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(metadata);
            Assert.Equal(["v"], Assert.IsType<string[]>(variables));
        }
        else
        {
            Assert.Null(metadata);
        }
    }

    [Fact]
    public async Task ConditionChecks_Should_ReportTheFirstClientError_When_RewritingReordersGuards()
    {
        // arrange
        const string document = """
            query Ordered($v: Boolean = false, $w: Boolean = true) {
              stores { name @skip(if: $v) ... on Grocery { other: name @include(if: $w) } }
            }
            """;
        await using var gateway = await ComposeAsync("""{"data":{"stores":[{"__typename":"Grocery"}]}}""");

        // act
        var result = await ExecuteAsync(gateway, document, new Dictionary<string, object?> { ["v"] = null, ["w"] = null });

        // assert
        result.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@skip(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null.",
                  "path": [
                    "stores",
                    0
                  ]
                }
              ],
              "data": {
                "stores": [
                  null
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 7)]
    public async Task Bind_Should_BoundSelectionVisits_When_NestedFieldsHaveAbstractTypes(
        bool conditionInAbstractBranch,
        int maximumVisits)
    {
        // arrange
        var parsed = Utf8GraphQLParser.Parse("query Bound($v: Boolean = true) { shop { name @include(if: $v) } }");
        var operation = (OperationDefinitionNode)parsed.Definitions[0];
        var leaf = conditionInAbstractBranch
            ? ((FieldNode)operation.SelectionSet.Selections[0]).SelectionSet!.Selections[0]
            : new FieldNode("name");
        var counted = new CountedSelections(leaf);
        var nested = new SelectionSetNode(counted);
        for (var i = 0; i < 4; i++)
        {
            nested = new SelectionSetNode([new FieldNode("related").WithSelectionSet(nested)]);
        }

        var selections = new SelectionSetNode([.. operation.SelectionSet.Selections,
            new FieldNode("stores").WithSelectionSet(nested)]);
        var document = parsed.WithDefinitions([operation.WithSelectionSet(selections)]);
        await using var gateway = await ComposeAsync("""{"data":{}}""");
        var schema = (FusionSchemaDefinition)gateway.Executor.Schema;
        const BindingFlags internalStatic = BindingFlags.Static | BindingFlags.NonPublic;
        const BindingFlags internalInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var captured = typeof(DocumentRewriter).GetMethod("CaptureClientConditions", internalStatic)!
            .Invoke(null, [document, null])!;
        counted.Visits = 0;

        // act
        var metadata = captured.GetType().GetMethod("Bind", internalInstance)!
            .Invoke(captured, [selections, schema.GetOperationType(OperationType.Query), schema]);

        // assert
        Assert.Null(metadata);
        Assert.InRange(counted.Visits, 1, maximumVisits);
    }

    private sealed class CountedSelections(ISelectionNode selection) : IReadOnlyList<ISelectionNode>
    {
        public int Visits { get; set; }

        public int Count => 1;

        public ISelectionNode this[int index]
        {
            get
            {
                Visits++;
                return selection;
            }
        }

        public IEnumerator<ISelectionNode> GetEnumerator()
        {
            yield return this[0];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static OperationPlan GetCachedPlan(FusionGateway gateway, string document)
    {
        var services = gateway.Executor.Schema.Services;
        var hash = services.GetRequiredService<IDocumentHashProvider>().ComputeHash(Encoding.UTF8.GetBytes(document));
        var cache = services.GetRequiredService<Cache<OperationPlan>>();
        Assert.True(cache.TryGet(hash.Value, out var plan));
        return plan;
    }

    private static Task<FusionGateway> ComposeAsync(
        string catalogReply,
        string reviewsReply = """{"data":{"_entities":[]}}""",
        ConcurrentQueue<ScriptedRequest>? catalogRequests = null,
        ConcurrentQueue<ScriptedRequest>? reviewsRequests = null)
        => FusionGatewayBuilder.ComposeAsync(
            (
                "catalog",
                () => ScriptedSubgraph.BuildAsync(
                    "catalog",
                    CatalogSdl,
                    request =>
                    {
                        catalogRequests?.Enqueue(request);
                        return ScriptedReply.Json(catalogReply);
                    })),
            (
                "reviews",
                () => ScriptedSubgraph.BuildAsync(
                    "reviews",
                    ReviewsSdl,
                    request =>
                    {
                        reviewsRequests?.Enqueue(request);
                        return ScriptedReply.Json(reviewsReply);
                    })));

    private static async Task<IExecutionResult> ExecuteAsync(
        FusionGateway gateway,
        string document,
        Dictionary<string, object?>? variables = null)
        => await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(document)
                .SetVariableValues(variables ?? new Dictionary<string, object?> { ["v"] = null })
                .Build(),
            TestContext.Current.CancellationToken);
}
