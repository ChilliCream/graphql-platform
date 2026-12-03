using System.Text.Json;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.LeafCoercion;

[Trait("Category", "Conformance")]
public sealed class LeafCoercionTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          intFraction: Reading
          intBeyond: Reading
          intNumericString: Reading
          intSpellings: Reading
          stringObject: Reading
          stringList: Reading
          stringNumber: Reading
          booleanWord: Reading
          idNumber: Reading
          enumUnknown: Reading
          listNotList: Reading
          listNested: Reading
          entityFraction: Reading
          alive: String
        }

        scalar Opaque

        type Reading @key(fields: "id") {
          id: ID!
          label: String
          count: Int
          counts: [Int]
          countsStrict: [Int!]
          name: String
          names: [String]
          namesStrict: [String!]
          flag: Boolean
          code: ID
          codes: [ID]
          nestedCodes: [[ID]]
          opaque: Opaque
          shade: Shade
          strict: Strict
        }

        type Strict {
          count: Int!
          name: String!
          flag: Boolean!
          code: ID!
          shade: Shade!
          names: [String]!
        }

        enum Shade {
          LIGHT
          DARK
        }
        """;

    private const string PricingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Reading @key(fields: "id") {
          id: ID!
          price: Int
        }
        """;

    [Fact]
    public async Task ListNotList_Should_NullEachPosition_When_SourceReturnsScalarForList()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"listNotList":{"label":"listNotList","counts":5,"names":"solo","namesStrict":"solo","strict":{"names":"solo"}},"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json("""{"data":{"_entities":[]}}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query ListNotList {
                      listNotList {
                        label
                        counts
                        names
                        namesStrict
                        strict {
                          names
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type '[Int]'.",
                  "path": [
                    "listNotList",
                    "counts"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type '[String]'.",
                  "path": [
                    "listNotList",
                    "names"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type '[String!]'.",
                  "path": [
                    "listNotList",
                    "namesStrict"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type '[String]!'.",
                  "path": [
                    "listNotList",
                    "strict",
                    "names"
                  ]
                }
              ],
              "data": {
                "listNotList": {
                  "label": "listNotList",
                  "counts": null,
                  "names": null,
                  "namesStrict": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task IntFraction_Should_NullEachInvalidValue_When_SourceReturnsFractionForInt()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"intFraction":{"label":"intFraction","count":1.5,"counts":[1,1.5,3],"countsStrict":[1,1.5,3],"strict":{"count":1.5}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query IntFraction {
                      intFraction {
                        label
                        count
                        counts
                        countsStrict
                        strict {
                          count
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'Int'.",
                  "path": [
                    "intFraction",
                    "count"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int'.",
                  "path": [
                    "intFraction",
                    "counts",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int!'.",
                  "path": [
                    "intFraction",
                    "countsStrict",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int!'.",
                  "path": [
                    "intFraction",
                    "strict",
                    "count"
                  ]
                }
              ],
              "data": {
                "intFraction": {
                  "label": "intFraction",
                  "count": null,
                  "counts": [
                    1,
                    null,
                    3
                  ],
                  "countsStrict": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task IntBeyond_Should_NullEachInvalidValue_When_SourceReturnsIntegerBeyond32Bits()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"intBeyond":{"label":"intBeyond","count":2147483648,"counts":[1,12345678901234567890,3],"countsStrict":[1,-2147483649,3],"strict":{"count":12345678901234567890}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query IntBeyond {
                      intBeyond {
                        label
                        count
                        counts
                        countsStrict
                        strict {
                          count
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'Int'.",
                  "path": [
                    "intBeyond",
                    "count"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int'.",
                  "path": [
                    "intBeyond",
                    "counts",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int!'.",
                  "path": [
                    "intBeyond",
                    "countsStrict",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int!'.",
                  "path": [
                    "intBeyond",
                    "strict",
                    "count"
                  ]
                }
              ],
              "data": {
                "intBeyond": {
                  "label": "intBeyond",
                  "count": null,
                  "counts": [
                    1,
                    null,
                    3
                  ],
                  "countsStrict": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task IntNumericString_Should_NullEachInvalidValue_When_SourceReturnsNumericStringForInt()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"intNumericString":{"label":"intNumericString","count":"7","counts":[1,"7",3],"countsStrict":[1,"7",3],"strict":{"count":"7"}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query IntNumericString {
                      intNumericString {
                        label
                        count
                        counts
                        countsStrict
                        strict {
                          count
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'Int'.",
                  "path": [
                    "intNumericString",
                    "count"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int'.",
                  "path": [
                    "intNumericString",
                    "counts",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int!'.",
                  "path": [
                    "intNumericString",
                    "countsStrict",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Int!'.",
                  "path": [
                    "intNumericString",
                    "strict",
                    "count"
                  ]
                }
              ],
              "data": {
                "intNumericString": {
                  "label": "intNumericString",
                  "count": null,
                  "counts": [
                    1,
                    null,
                    3
                  ],
                  "countsStrict": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task IntSpellings_Should_KeepSourceSpellings_When_SourceReturnsIntegralNumbersInOtherSpellings()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"intSpellings":{"label":"intSpellings","count":1e0,"counts":[1.0,-0,1E+0],"countsStrict":[1e0,2,3],"strict":{"count":-0}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query IntSpellings {
                      intSpellings {
                        label
                        count
                        counts
                        countsStrict
                        strict {
                          count
                        }
                      }
                      alive
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "intSpellings": {
                  "label": "intSpellings",
                  "count": 1e0,
                  "counts": [
                    1.0,
                    -0,
                    1E+0
                  ],
                  "countsStrict": [
                    1e0,
                    2,
                    3
                  ],
                  "strict": {
                    "count": -0
                  }
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task StringObject_Should_NullEachInvalidValue_When_SourceReturnsObjectForString()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"stringObject":{"label":"stringObject","name":{"a":1},"names":["a",{"a":1},"c"],"namesStrict":["a",{"a":1},"c"],"strict":{"name":{"a":1}}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query StringObject {
                      stringObject {
                        label
                        name
                        names
                        namesStrict
                        strict {
                          name
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'String'.",
                  "path": [
                    "stringObject",
                    "name"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'String'.",
                  "path": [
                    "stringObject",
                    "names",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'String!'.",
                  "path": [
                    "stringObject",
                    "namesStrict",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'String!'.",
                  "path": [
                    "stringObject",
                    "strict",
                    "name"
                  ]
                }
              ],
              "data": {
                "stringObject": {
                  "label": "stringObject",
                  "name": null,
                  "names": [
                    "a",
                    null,
                    "c"
                  ],
                  "namesStrict": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task StringList_Should_NullEachInvalidValue_When_SourceReturnsListForString()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"stringList":{"label":"stringList","name":["a"],"strict":{"name":["a"]}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query StringList {
                      stringList {
                        label
                        name
                        strict {
                          name
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'String'.",
                  "path": [
                    "stringList",
                    "name"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'String!'.",
                  "path": [
                    "stringList",
                    "strict",
                    "name"
                  ]
                }
              ],
              "data": {
                "stringList": {
                  "label": "stringList",
                  "name": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task StringNumber_Should_NullEachInvalidValue_When_SourceReturnsNumberForString()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"stringNumber":{"label":"stringNumber","name":5,"names":["a",5,"c"],"strict":{"name":5}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query StringNumber {
                      stringNumber {
                        label
                        name
                        names
                        strict {
                          name
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'String'.",
                  "path": [
                    "stringNumber",
                    "name"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'String'.",
                  "path": [
                    "stringNumber",
                    "names",
                    1
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'String!'.",
                  "path": [
                    "stringNumber",
                    "strict",
                    "name"
                  ]
                }
              ],
              "data": {
                "stringNumber": {
                  "label": "stringNumber",
                  "name": null,
                  "names": [
                    "a",
                    null,
                    "c"
                  ],
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task BooleanWord_Should_NullEachInvalidValue_When_SourceReturnsWordForBoolean()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"booleanWord":{"label":"booleanWord","flag":"yes","strict":{"flag":"yes"}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query BooleanWord {
                      booleanWord {
                        label
                        flag
                        strict {
                          flag
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'Boolean'.",
                  "path": [
                    "booleanWord",
                    "flag"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Boolean!'.",
                  "path": [
                    "booleanWord",
                    "strict",
                    "flag"
                  ]
                }
              ],
              "data": {
                "booleanWord": {
                  "label": "booleanWord",
                  "flag": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdNumber_Should_SerializeString_When_SourceReturnsIntegralNumberForId(bool indented)
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"idNumber":{"label":"idNumber","code":7,"strict":{"code":7}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query IdNumber {
                      idNumber {
                        label
                        code
                        strict {
                          code
                        }
                      }
                      alive
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        using var wire = JsonDocument.Parse(result.ToJson(withIndentations: indented));
        using var expected = JsonDocument.Parse(
            """
            {"data":{"idNumber":{"label":"idNumber","code":"7","strict":{"code":"7"}},"alive":"yes"}}
            """);
        Assert.Equal(expected.RootElement, wire.RootElement, JsonElement.DeepEquals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdNumber_Should_PreserveExactValue_When_NegativeExponentExceedsOneMillion(bool indented)
    {
        // arrange
        var trailingZeros = new string('0', 1_000_001);
        var catalogReply =
            $$$$"""
            {"data":{"idNumber":{"code":1{{{{trailingZeros}}}}e-1000001}}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument("{ idNumber { code } }").Build(),
            TestContext.Current.CancellationToken);

        // assert
        using var wire = JsonDocument.Parse(result.ToJson(withIndentations: indented));
        using var expected = JsonDocument.Parse("""{"data":{"idNumber":{"code":"1"}}}""");
        Assert.Equal(expected.RootElement, wire.RootElement, JsonElement.DeepEquals);
    }

    [Fact]
    public async Task IdList_Should_SerializeCanonicalDigits_When_SourceUsesDifferentIntegralSpellings()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"idNumber":{"codes":[-12,7.0,7e0,0.07e2,700e-2,7e2,-0.00,9007199254740993,"007",7.5,true]}}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument("{ idNumber { codes } }").Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The source schema returned a value that is not valid for the type 'ID'.",
                  "path": [
                    "idNumber",
                    "codes",
                    9
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'ID'.",
                  "path": [
                    "idNumber",
                    "codes",
                    10
                  ]
                }
              ],
              "data": {
                "idNumber": {
                  "codes": [
                    "-12",
                    "7",
                    "7",
                    "7",
                    "7",
                    "700",
                    "0",
                    "9007199254740993",
                    "007",
                    null,
                    null
                  ]
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("1e25", 0)]
    [InlineData("123456789012345678901", 0)]
    [InlineData("1e999999999999999999999999", 0)]
    [InlineData("e-1000001", 1_000_000)]
    public async Task IdNumber_Should_NullFieldWithError_When_SourceNumberIsOversizedOrFractional(
        string number,
        int trailingZeros)
    {
        // arrange
        if (trailingZeros > 0)
        {
            number = "1" + new string('0', trailingZeros) + number;
        }

        var catalogReply = $$$$"""{"data":{"idNumber":{"code":{{{{number}}}} }}}""";
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument("{ idNumber { code } }").Build(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Single(Assert.IsType<OperationResult>(result).Errors!);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The source schema returned a value that is not valid for the type 'ID'.",
                  "path": [
                    "idNumber",
                    "code"
                  ]
                }
              ],
              "data": {
                "idNumber": {
                  "code": null
                }
              }
            }
            """);
    }

    [Fact]
    public async Task IdNumber_Should_PropagateNull_When_NonNullIdExceedsTwentyDigits()
    {
        // arrange
        const string catalogReply = """{"data":{"idNumber":{"code":1e19,"strict":{"code":1e25}}}}""";
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument("{ idNumber { code strict { code } } }").Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The source schema returned a value that is not valid for the type 'ID!'.",
                  "path": [
                    "idNumber",
                    "strict",
                    "code"
                  ]
                }
              ],
              "data": {
                "idNumber": {
                  "code": "10000000000000000000",
                  "strict": null
                }
              }
            }
            """);
    }

    [Fact]
    public async Task IdList_Should_SerializeDigits_When_LongLexemeFitsTwentyDigits()
    {
        // arrange
        var fraction = new string('0', 4096);
        var catalogReply =
            $$$$"""
            {"data":{"idNumber":{"nestedCodes":[[-7.{{{{fraction}}}}e19,-9223372036854775808]],"opaque":7e130}}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument("{ idNumber { nestedCodes opaque } }").Build(),
            TestContext.Current.CancellationToken);

        // assert
        using var wire = JsonDocument.Parse(result.ToJson(withIndentations: false));
        var reading = wire.RootElement.GetProperty("data").GetProperty("idNumber");
        var codes = reading.GetProperty("nestedCodes")[0];
        Assert.Equal("-70000000000000000000", codes[0].GetString());
        Assert.Equal("-9223372036854775808", codes[1].GetString());
        Assert.Equal("7e130", reading.GetProperty("opaque").GetRawText());
    }

    [Fact]
    public async Task ListNested_Should_NullEachInvalidElement_When_SourceReturnsListForStringElement()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"listNested":{"label":"listNested","names":[["a"],"b","c"],"namesStrict":[["a"],"b","c"],"strict":{"names":[["a"]]}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query ListNested {
                      listNested {
                        label
                        names
                        namesStrict
                        strict {
                          names
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'String'.",
                  "path": [
                    "listNested",
                    "names",
                    0
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'String!'.",
                  "path": [
                    "listNested",
                    "namesStrict",
                    0
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'String'.",
                  "path": [
                    "listNested",
                    "strict",
                    "names",
                    0
                  ]
                }
              ],
              "data": {
                "listNested": {
                  "label": "listNested",
                  "names": [
                    null,
                    "b",
                    "c"
                  ],
                  "namesStrict": null,
                  "strict": {
                    "names": [
                      null
                    ]
                  }
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task EntityFraction_Should_NullPrice_When_EntitySourceReturnsFractionForInt()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"entityFraction":{"label":"entityFraction","id":"entityFraction"},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[{"price":1.5}]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query EntityFraction {
                      entityFraction {
                        label
                        price
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'Int'.",
                  "path": [
                    "entityFraction",
                    "price"
                  ]
                }
              ],
              "data": {
                "entityFraction": {
                  "label": "entityFraction",
                  "price": null
                },
                "alive": "yes"
              }
            }
            """);
    }

    [Fact]
    public async Task EnumUnknown_Should_NullEachInvalidValue_When_SourceReturnsUnknownEnumValue()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"enumUnknown":{"label":"enumUnknown","shade":"MAUVE","strict":{"shade":"MAUVE"}},"alive":"yes"}}
            """;

        const string pricingReply =
            """
            {"data":{"_entities":[]}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                _ => ScriptedReply.Json(pricingReply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query EnumUnknown {
                      enumUnknown {
                        label
                        shade
                        strict {
                          shade
                        }
                      }
                      alive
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
                  "message": "The source schema returned a value that is not valid for the type 'Shade'.",
                  "path": [
                    "enumUnknown",
                    "shade"
                  ]
                },
                {
                  "message": "The source schema returned a value that is not valid for the type 'Shade!'.",
                  "path": [
                    "enumUnknown",
                    "strict",
                    "shade"
                  ]
                }
              ],
              "data": {
                "enumUnknown": {
                  "label": "enumUnknown",
                  "shade": null,
                  "strict": null
                },
                "alive": "yes"
              }
            }
            """);
    }
}
