using System.Collections.Concurrent;
using System.Text.Json;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class InterfaceObjectNestedListKeyTests : FusionTestBase
{
    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };

    [Fact]
    public async Task NestedList_Should_KeepLookedUpFieldOfEachItem_When_FragmentReadsListAgain()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                bits {
                  id
                  rating
                }
                ... on Car {
                  bits {
                    name
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepLookedUpFieldOfEachItem_When_FragmentSelectsKeyAgain()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                bits {
                  id
                  rating
                }
                ... on Car {
                  bits {
                    id
                    name
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepLookedUpFieldOfEachItem_When_ListIsBelowObject()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                twin {
                  id
                  bits {
                    id
                    rating
                  }
                  ... on Car {
                    bits {
                      name
                    }
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "twin": {
                    "id": "2",
                    "bits": [
                      {
                        "id": "1",
                        "rating": "Rating 1"
                      },
                      {
                        "id": "2",
                        "rating": "Rating 2"
                      }
                    ]
                  }
                },
                {
                  "id": "2",
                  "twin": {
                    "id": "1",
                    "bits": [
                      {
                        "id": "1",
                        "rating": "Rating 1",
                        "name": "Bit 1"
                      },
                      {
                        "id": "2",
                        "rating": "Rating 2",
                        "name": "Bit 2"
                      }
                    ]
                  }
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "twin": {
                    "id": "1",
                    "bits": [
                      {
                        "id": "2",
                        "rating": "Rating 2",
                        "name": "Bit 2"
                      },
                      {
                        "id": "1",
                        "rating": "Rating 1",
                        "name": "Bit 1"
                      }
                    ]
                  }
                },
                {
                  "id": "1",
                  "twin": {
                    "id": "2",
                    "bits": [
                      {
                        "id": "2",
                        "rating": "Rating 2"
                      },
                      {
                        "id": "1",
                        "rating": "Rating 1"
                      }
                    ]
                  }
                }
              ]
            }
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepLookedUpFieldOfEachItem_When_FieldOfParentFails()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                twins {
                  id
                  badn
                  bits {
                    id
                    rating
                  }
                  ... on Car {
                    bits {
                      name
                    }
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "twins": [
                    {
                      "id": "1",
                      "badn": "Bad[Owner 1]",
                      "bits": [
                        {
                          "id": "1",
                          "rating": "Rating 1",
                          "name": "Bit 1"
                        },
                        {
                          "id": "2",
                          "rating": "Rating 2",
                          "name": "Bit 2"
                        }
                      ]
                    },
                    {
                      "id": "2",
                      "badn": null,
                      "bits": [
                        {
                          "id": "1",
                          "rating": "Rating 1"
                        },
                        {
                          "id": "2",
                          "rating": "Rating 2"
                        }
                      ]
                    }
                  ]
                },
                {
                  "id": "2",
                  "twins": [
                    {
                      "id": "3",
                      "badn": "Bad[Owner 3]",
                      "bits": [
                        {
                          "id": "1",
                          "rating": "Rating 1",
                          "name": "Bit 1"
                        },
                        {
                          "id": "2",
                          "rating": "Rating 2",
                          "name": "Bit 2"
                        }
                      ]
                    },
                    {
                      "id": "4",
                      "badn": null,
                      "bits": [
                        {
                          "id": "1",
                          "rating": "Rating 1"
                        },
                        {
                          "id": "2",
                          "rating": "Rating 2"
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            [
              {
                "message": "bad",
                "path": [
                  "items",
                  0,
                  "twins",
                  1,
                  "badn"
                ]
              },
              {
                "message": "bad",
                "path": [
                  "items",
                  1,
                  "twins",
                  1,
                  "badn"
                ]
              }
            ]
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "twins": [
                    {
                      "id": "4",
                      "badn": null,
                      "bits": [
                        {
                          "id": "2",
                          "rating": "Rating 2"
                        },
                        {
                          "id": "1",
                          "rating": "Rating 1"
                        }
                      ]
                    },
                    {
                      "id": "3",
                      "badn": "Bad[Owner 3]",
                      "bits": [
                        {
                          "id": "2",
                          "rating": "Rating 2",
                          "name": "Bit 2"
                        },
                        {
                          "id": "1",
                          "rating": "Rating 1",
                          "name": "Bit 1"
                        }
                      ]
                    }
                  ]
                },
                {
                  "id": "1",
                  "twins": [
                    {
                      "id": "2",
                      "badn": null,
                      "bits": [
                        {
                          "id": "2",
                          "rating": "Rating 2"
                        },
                        {
                          "id": "1",
                          "rating": "Rating 1"
                        }
                      ]
                    },
                    {
                      "id": "1",
                      "badn": "Bad[Owner 1]",
                      "bits": [
                        {
                          "id": "2",
                          "rating": "Rating 2",
                          "name": "Bit 2"
                        },
                        {
                          "id": "1",
                          "rating": "Rating 1",
                          "name": "Bit 1"
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            [
              {
                "message": "bad",
                "path": [
                  "items",
                  0,
                  "twins",
                  0,
                  "badn"
                ]
              },
              {
                "message": "bad",
                "path": [
                  "items",
                  1,
                  "twins",
                  0,
                  "badn"
                ]
              }
            ]
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepLookedUpFieldOfEachItem_When_FragmentHasInclude()
    {
        // arrange
        const string operation =
            """
            query($a: Boolean!) {
              items {
                id
                bits {
                  id
                  rating
                }
                ... on Car @include(if: $a) {
                  bits {
                    name
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(
            operation,
            new Dictionary<string, object?> { ["a"] = true });

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_ReadKeyByItsField_When_KeyHasAlias()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                bits {
                  x: id
                  rating
                }
                ... on Car {
                  bits {
                    name
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "bits": [
                    {
                      "x": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    },
                    {
                      "x": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "bits": [
                    {
                      "x": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "x": "2",
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "bits": [
                    {
                      "x": "2",
                      "rating": "Rating 2"
                    },
                    {
                      "x": "1",
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "bits": [
                    {
                      "x": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    },
                    {
                      "x": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepLookedUpFieldOfEachItem_When_KeyOccursTwice()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                pairedBits {
                  id
                  rating
                }
                ... on Car {
                  pairedBits {
                    name
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "pairedBits": [
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "pairedBits": [
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "pairedBits": [
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "pairedBits": [
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    /// <summary>
    /// Executes the operation once for each order in which the first read can receive the items.
    /// Every result holds the requests per source schema and the response.
    /// </summary>
    [Fact]
    public async Task NestedList_Should_ReadKeyFromAnySelection_When_FirstSelectionOfKeyIsExcluded()
    {
        // arrange
        const string operation =
            """
            query($b: Boolean!) {
              items {
                id
                bits {
                  x: id @include(if: $b)
                  id
                  rating
                }
                ... on Car {
                  bits {
                    name
                  }
                }
              }
            }
            """;

        // act
        List<string> results =
        [
            .. await ExecuteInBothListOrdersAsync(operation, new Dictionary<string, object?> { ["b"] = false }),
            .. await ExecuteInBothListOrdersAsync(operation, new Dictionary<string, object?> { ["b"] = true })
        ];

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "name": "Bit 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "x": "1",
                      "name": "Bit 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "x": "2",
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "x": "1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "x": "2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "x": "2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "x": "1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2",
                      "x": "2",
                      "name": "Bit 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1",
                      "x": "1",
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_CompareKeyUnderBothNames_When_FirstReadHasKeyOnlyForLookup()
    {
        // arrange
        const string operation =
            """
            {
              items {
                i: id
                bits {
                  rating
                }
                ... on Car {
                  bits {
                    x: id
                    name
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "i": "1",
                  "bits": [
                    {
                      "rating": "Rating 1",
                      "x": "1",
                      "name": "Bit 1"
                    },
                    {
                      "rating": "Rating 2",
                      "x": "2",
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "i": "2",
                  "bits": [
                    {
                      "rating": "Rating 1"
                    },
                    {
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "i": "2",
                  "bits": [
                    {
                      "rating": "Rating 2"
                    },
                    {
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "i": "1",
                  "bits": [
                    {
                      "rating": "Rating 2",
                      "x": "2",
                      "name": "Bit 2"
                    },
                    {
                      "rating": "Rating 1",
                      "x": "1",
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedList_Should_KeepEachRating_When_FragmentDoesNotSelectTheKey(bool rotate)
    {
        // arrange
        const string operation =
            """
            query($a: Boolean!) {
              items {
                id
                bits @include(if: $a) { rating }
                ... on Car { bits { name } }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation, new() { ["a"] = true }, rotate);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "bits": [
                    {
                      "name": "Bit 1",
                      "rating": "Rating 1"
                    },
                    {
                      "name": "Bit 2",
                      "rating": "Rating 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "bits": [
                    {
                      "rating": "Rating 1"
                    },
                    {
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "bits": [
                    {
                      "rating": "Rating 2"
                    },
                    {
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "bits": [
                    {
                      "name": "Bit 2",
                      "rating": "Rating 2"
                    },
                    {
                      "name": "Bit 1",
                      "rating": "Rating 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedList_Should_ReportKeyError_When_OnlySecondReadFails(bool rotate)
    {
        // arrange
        const string operation =
            """
            query($a: Boolean!) {
              items {
                id
                bits @include(if: $a) { id rating }
                ... on Car { bits { name } }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(
            operation, new() { ["a"] = true }, rotate, failSecondKey: true);

        // assert
        Assert.Collection(results, start0 => Check(start0, 0), start1 => Check(start1, 1));

        void Check(string result, int start)
        {
            var lines = result.Split('\n', 3);
            Assert.Equal("null", lines[1]);
            using var errors = JsonDocument.Parse(lines[2]);
            var error = Assert.Single(errors.RootElement.EnumerateArray());
            Assert.Equal("keyfail", error.GetProperty("message").GetString());
            var bitIndex = rotate ? start : 1 - start;
            Assert.Equal(
                $"[\"items\",{start},\"bits\",{bitIndex},\"id\"]",
                JsonSerializer.Serialize(error.GetProperty("path")));
        }
    }

    [Fact]
    public async Task NestedList_Should_NotReadUnrelatedKey_When_ListBranchesAreDisjoint()
    {
        // arrange
        const string operation = "{ items { id ... on Bike { bits { id rating } } ... on Car { bits { name } } } }";

        // act
        var results = await ExecuteInBothListOrdersAsync(operation, failKeyFor: "1");

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "1",
                  "bits": [
                    {
                      "name": "Bit 1"
                    },
                    {
                      "name": "Bit 2"
                    }
                  ]
                },
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    },
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    }
                  ]
                }
              ]
            }
            """,
            """
            A: 1, B: 2, D: 1
            {
              "items": [
                {
                  "id": "2",
                  "bits": [
                    {
                      "id": "2",
                      "rating": "Rating 2"
                    },
                    {
                      "id": "1",
                      "rating": "Rating 1"
                    }
                  ]
                },
                {
                  "id": "1",
                  "bits": [
                    {
                      "name": "Bit 2"
                    },
                    {
                      "name": "Bit 1"
                    }
                  ]
                }
              ]
            }
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepNamesWithTheirKeys_When_ProviderKeyIsGuarded()
    {
        // arrange
        const string operation = """
            query($b: Boolean!) {
              items {
                id
                bits { ... @include(if: $b) { id label } }
                ... on Car { bits { name } }
              }
            }
            """;
        var variables = new Dictionary<string, object?> { ["b"] = true };

        // act
        var results = await ExecuteInBothListOrdersAsync(operation, variables);

        // assert
        Assert.Collection(results, Check, Check);

        static void Check(string result)
        {
            var lines = result.Split('\n', 2);
            Assert.Equal("A: 1, B: 2", lines[0]);
            using var data = JsonDocument.Parse(lines[1]);
            var car = data.RootElement.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("id").GetString() == "1");
            var names = car.GetProperty("bits").EnumerateArray().ToDictionary(
                bit => bit.GetProperty("id").GetString()!, bit => bit.GetProperty("name").GetString());
            Assert.Equal("Bit 1", names["1"]);
            Assert.Equal("Bit 2", names["2"]);
        }
    }

    private async Task<List<string>> ExecuteInBothListOrdersAsync(
        string operation,
        Dictionary<string, object?>? variables = null,
        bool rotate = true,
        bool failSecondKey = false,
        string? failKeyFor = null)
    {
        var results = new List<string>();

        foreach (var start in new[] { 0, 1 })
        {
            using var serverA = CreateSourceSchema(
                "A",
                b => b.AddQueryType<A.Query>().AddType<A.Car>().AddType<A.Bike>());
            using var serverB = CreateSourceSchema(
                "B",
                b => b
                    .AddQueryType<B.Query>()
                    .AddObjectType<B.Item>(d => d.Directive(InterfaceObject.Instance)),
                services => services.AddSingleton(new ListOrder(start, rotate, failSecondKey, failKeyFor)));
            using var serverD = CreateSourceSchema(
                "D",
                b => b.AddQueryType<D.Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("A", serverA),
                ("B", serverB),
                ("D", serverD)
            ]);

            using var client = GraphQLHttpClient.Create(gateway.CreateClient());

            using var result = await client.PostAsync(
                new OperationRequest(operation, variables: variables),
                new Uri("http://localhost:5000/graphql"),
                TestContext.Current.CancellationToken);

            using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);

            var requests = gateway.Interactions
                .OrderBy(t => t.Key, StringComparer.Ordinal)
                .Select(t => $"{t.Key}: {t.Value.Count}");

            var data = JsonSerializer.Serialize(response.Data, s_indented);
            var errors = response.Errors.ValueKind is JsonValueKind.Undefined
                ? ""
                : $"\n{JsonSerializer.Serialize(response.Errors, s_indented)}";
            results.Add($"{string.Join(", ", requests)}\n{data}{errors}");
        }

        return results;
    }

    /// <summary>
    /// Orders each list starting at <paramref name="start"/>. When <paramref name="rotate"/> is true,
    /// successive reads of the same field rotate by one item.
    /// </summary>
    public sealed class ListOrder(int start, bool rotate, bool failSecondKey, string? failKeyFor)
    {
        private readonly ConcurrentDictionary<string, int> _calls = [];

        public bool FailsKey(string field, string itemId)
            => itemId == failKeyFor || failSecondKey && _calls[field] > 0;

        public List<T> Apply<T>(string field, List<T> list)
        {
            var call = _calls.AddOrUpdate(field, 0, (_, count) => count + 1);
            var offset = (start + (rotate ? call : 0)) % list.Count;
            return [.. list.Skip(offset), .. list.Take(offset)];
        }
    }

    public static class A
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public IItem GetItemById(string id) => id is "1" or "3" ? new Car(id) : new Bike(id);
        }

        [InterfaceType("Item")]
        [EntityKey("id")]
        public interface IItem
        {
            string Id { get; }

            string? OwnerName { get; }
        }

        [EntityKey("id")]
        public sealed record Car(string Id) : IItem
        {
            public string? OwnerName => $"Owner {Id}";
        }

        [EntityKey("id")]
        public sealed record Bike(string Id) : IItem
        {
            public string? OwnerName => $"Owner {Id}";
        }
    }

    public static class B
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] ListOrder order)
                => order.Apply("items", [new Item("1"), new Item("2")]);

            [Lookup]
            [Internal]
            public Item GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public Item GetTwin() => new(Id == "1" ? "2" : "1");

            public List<Item> GetTwins([Service] ListOrder order)
                => order.Apply<Item>(
                    $"twins of {Id}",
                    Id == "1" ? [new Item("1"), new Item("2")] : [new Item("3"), new Item("4")]);

            // Bit has no lookup in this schema, so the list is read again for a fragment.
            public List<Bit> GetBits([Service] ListOrder order)
            {
                var field = $"bits of {Id}";
                var bits = order.Apply(field, [new Bit("1", false), new Bit("2", false)]);
                return order.FailsKey(field, Id)
                    ? [.. bits.Select(bit => bit.Value == "2" ? bit with { FailKey = true } : bit)]
                    : bits;
            }

            public List<Bit> GetPairedBits([Service] ListOrder order)
                => order.Apply($"paired bits of {Id}", [new Bit("1", false), new Bit("1", false), new Bit("2", false)]);

            public string? GetBadn([Require("ownerName")] string? name)
                => Id is "2" or "4" ? throw new GraphQLException("bad") : $"Bad[{name}]";
        }

        [EntityKey("id")]
        public sealed record Bit([property: GraphQLIgnore] string Value, [property: GraphQLIgnore] bool FailKey)
        {
            public string Id => FailKey ? throw new GraphQLException("keyfail") : Value;

            public string Name => $"Bit {Value}";

            public string Label => $"Label {Value}";
        }
    }

    public static class D
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Bit? GetBitById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Bit(string Id)
        {
            public string Rating => $"Rating {Id}";
        }
    }
}
