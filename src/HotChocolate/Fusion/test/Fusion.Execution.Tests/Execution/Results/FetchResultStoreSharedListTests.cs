using System.Text;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Results;

public sealed class FetchResultStoreSharedListTests : FusionTestBase
{
    private static readonly FusionSchemaDefinition s_schema = ComposeSchema(
        """
        # name: A
        type Query {
          items: [Item] @shareable
          strictItems: [Item!] @shareable
        }
        type Item @shareable {
          id: ID
          sku: String
          tenant: String
          code: String
          a: String
        }
        """,
        """
        # name: B
        type Query {
          items: [Item] @shareable
          strictItems: [Item!] @shareable
        }
        type Item @shareable {
          id: ID
          sku: String
          tenant: String
          code: String
          b: String
        }
        """,
        """
        # name: C
        type Query {
          itemById(id: ID!): Item @lookup @internal
          itemBySku(sku: String!): Item @lookup @internal
          itemByCode(tenant: String!, code: String!): Item @lookup @internal
        }
        type Item {
          id: ID!
          sku: String!
          tenant: String!
          code: String!
          c: String
        }
        """);

    private static readonly FusionSchemaDefinition s_interfaceSchema = ComposeSchema(
        """
        # name: A
        type Query {
          things: [Thing] @shareable
        }
        interface Thing {
          a: String
        }
        type Car implements Thing @shareable {
          id: ID
          a: String
        }
        type Van implements Thing @shareable {
          sku: String
          a: String
        }
        """,
        """
        # name: B
        type Query {
          things: [Thing] @shareable
        }
        interface Thing {
          b: String
        }
        type Car implements Thing @shareable {
          id: ID
          b: String
        }
        type Van implements Thing @shareable {
          sku: String
          b: String
        }
        """,
        """
        # name: C
        type Query {
          carById(id: ID!): Car @lookup @internal
          vanBySku(sku: String!): Van @lookup @internal
        }
        type Car {
          id: ID!
          c: String
        }
        type Van {
          sku: String!
          c: String
        }
        """);

    [Fact]
    public void AddPartialResult_Should_WriteItemToItemWithSameKey_When_SecondListHasAnotherOrder()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","a":"A1"},
                  {"id":"2","a":"A2"},
                  {"id":"3","a":"A3"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"id":"3","b":"B3"},
                  {"id":"1","b":"B1"},
                  {"id":"2","b":"B2"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "id": "2",
                  "a": "A2",
                  "b": "B2"
                },
                {
                  "id": "3",
                  "a": "A3",
                  "b": "B3"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_WriteItemToItemLeftOver_When_KeyIsNull()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","a":"A1"},
                  {"id":null,"a":"A2"},
                  {"id":"3","a":"A3"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"id":"3","b":"B3"},
                  {"id":null,"b":"B2"},
                  {"id":"1","b":"B1"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "id": null,
                  "a": "A2",
                  "b": "B2"
                },
                {
                  "id": "3",
                  "a": "A3",
                  "b": "B3"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_WriteNullToItemLeftOver_When_ItemIsNullInSecondList()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","a":"A1"},
                  {"id":"2","a":"A2"},
                  {"id":"3","a":"A3"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"id":"3","b":"B3"},
                  null,
                  {"id":"1","b":"B1"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1"
                },
                null,
                {
                  "id": "3",
                  "a": "A3",
                  "b": "B3"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_KeepNullItem_When_ItemIsNullInFirstList()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","a":"A1"},
                  null,
                  {"id":"3","a":"A3"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"id":"3","b":"B3"},
                  {"id":"2","b":"B2"},
                  {"id":"1","b":"B1"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1"
                },
                null,
                {
                  "id": "3",
                  "a": "A3",
                  "b": "B3"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_ReportErrorAtItemLeftOver_When_ItemOfNonNullListIsNull()
    {
        // act
        var result = Merge(
            s_schema,
            "{ strictItems { id a b } }",
            ("A",
                """
                {"data":{"strictItems":[
                  {"id":"1","a":"A1"},
                  {"id":"2","a":"A2"},
                  {"id":"3","a":"A3"}
                ]}}
                """),
            ("B",
                """
                {"data":{"strictItems":[null,
                  {"id":"3","b":"B3"},
                  {"id":"1","b":"B1"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "strictItems": null
            }
            Cannot return null for non-nullable field. at strictItems[1]
            """);
    }

    [Fact]
    public void AddPartialResult_Should_WriteItemToItemLeftOver_When_ItemIsInOneListOnly()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","a":"A1"},
                  {"id":"2","a":"A2"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"id":"3","b":"B3"},
                  {"id":"1","b":"B1"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "id": "3",
                  "a": "A2",
                  "b": "B3"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_WriteNthItemToNthItemWithSameKey_When_KeyOccursTwice()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","a":"A1"},
                  {"id":"1","a":"A1b"},
                  {"id":"2","a":"A2"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"id":"2","b":"B2"},
                  {"id":"1","b":"B1"},
                  {"id":"1","b":"B1b"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "id": "1",
                  "a": "A1b",
                  "b": "B1b"
                },
                {
                  "id": "2",
                  "a": "A2",
                  "b": "B2"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_ReportError_When_ListsHaveDifferentLengths()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","a":"A1"},
                  {"id":"2","a":"A2"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"id":"2","b":"B2"},
                  {"id":"1","b":"B1"},
                  {"id":"3","b":"B3"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": null
            }
            Cannot merge shared list results with different lengths. at items
            """);
    }

    [Fact]
    public void AddPartialResult_Should_ReadKeyByField_When_KeyFieldHasAlias()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id: a x: id b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"A1","x":"1"},
                  {"id":"A2","x":"2"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"x":"2","b":"B2"},
                  {"x":"1","b":"B1"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "A1",
                  "x": "1",
                  "b": "B1"
                },
                {
                  "id": "A2",
                  "x": "2",
                  "b": "B2"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_UseSecondKey_When_SecondListHasOnlySecondKey()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id sku a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","sku":"K1","a":"A1"},
                  {"id":"2","sku":"K2","a":"A2"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"sku":"K2","b":"B2"},
                  {"sku":"K1","b":"B1"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "1",
                  "sku": "K1",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "id": "2",
                  "sku": "K2",
                  "a": "A2",
                  "b": "B2"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_UseKeyOfEachType_When_ItemTypesHaveDifferentKeys()
    {
        // act
        var result = Merge(
            s_interfaceSchema,
            "{ things { b ... on Car { id a } ... on Van { sku a } } }",
            ("A",
                """
                {"data":{"things":[
                {"__typename":"Car","id":"1","a":"A1"},
                {"__typename":"Van","sku":"1","a":"A2"},
                {"__typename":"Car","id":"2","a":"A3"}]}}
                """),
            ("B",
                """
                {"data":{"things":[
                {"__typename":"Van","sku":"1","b":"B2"},
                {"__typename":"Car","id":"2","b":"B3"},
                {"__typename":"Car","id":"1","b":"B1"}]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "things": [
                {
                  "b": "B1",
                  "id": "1",
                  "a": "A1"
                },
                {
                  "b": "B2",
                  "sku": "1",
                  "a": "A2"
                },
                {
                  "b": "B3",
                  "id": "2",
                  "a": "A3"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_WriteItemWithoutKeyToItemLeftOver_When_OtherItemsHaveAnotherOrder()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A",
                """
                {"data":{"items":[{"id":"1","a":"A1"},{"id":null,"a":"A2"},{"id":"3","a":"A3"},{"id":"4","a":"A4"}]}}
                """),
            ("B",
                """
                {"data":{"items":[{"id":"4","b":"B4"},{"id":null,"b":"B2"},{"id":"1","b":"B1"},{"id":"3","b":"B3"}]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "id": null,
                  "a": "A2",
                  "b": "B2"
                },
                {
                  "id": "3",
                  "a": "A3",
                  "b": "B3"
                },
                {
                  "id": "4",
                  "a": "A4",
                  "b": "B4"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_ReadKeyFromAnySelection_When_FirstSelectionOfKeyIsExcluded()
    {
        // arrange
        const string operation = "query($b: Boolean!) { items { x: id @include(if: $b) id a b } }";

        // act
        var excluded = Merge(
            s_schema,
            operation,
            includeFlags: 0,
            ("A",
                """
                {"data":{"items":[
                  {"id":"1","a":"A1"},
                  {"id":"2","a":"A2"},
                  {"id":"3","a":"A3"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"id":"3","b":"B3"},
                  {"id":"1","b":"B1"},
                  {"id":"2","b":"B2"}
                ]}}
                """));
        var included = Merge(
            s_schema,
            operation,
            includeFlags: 1,
            ("A",
                """
                {"data":{"items":[{"id":"1","a":"A1","x":"1"},{"id":"2","a":"A2","x":"2"},{"id":"3","a":"A3","x":"3"}]}}
                """),
            ("B",
                """
                {"data":{"items":[{"x":"3","id":"3","b":"B3"},{"x":"1","id":"1","b":"B1"},{"x":"2","id":"2","b":"B2"}]}}
                """));

        // assert
        new[] { excluded, included }.MatchInlineSnapshots(
        [
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "id": "2",
                  "a": "A2",
                  "b": "B2"
                },
                {
                  "id": "3",
                  "a": "A3",
                  "b": "B3"
                }
              ]
            }
            """,
            """
            {
              "items": [
                {
                  "id": "1",
                  "a": "A1",
                  "b": "B1",
                  "x": "1"
                },
                {
                  "id": "2",
                  "a": "A2",
                  "b": "B2",
                  "x": "2"
                },
                {
                  "id": "3",
                  "a": "A3",
                  "b": "B3",
                  "x": "3"
                }
              ]
            }
            """
        ]);
    }

    [Fact]
    public void AddPartialResult_Should_WriteItemToItemWithSameKey_When_KeyHasTwoFieldsWithEqualFirstValue()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { tenant code a b } }",
            ("A",
                """
                {"data":{"items":[
                  {"tenant":"t","code":"1","a":"A1"},
                  {"tenant":"t","code":"2","a":"A2"},
                  {"tenant":"t","code":"3","a":"A3"}
                ]}}
                """),
            ("B",
                """
                {"data":{"items":[
                  {"tenant":"t","code":"3","b":"B3"},
                  {"tenant":"t","code":"1","b":"B1"},
                  {"tenant":"t","code":"2","b":"B2"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "tenant": "t",
                  "code": "1",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "tenant": "t",
                  "code": "2",
                  "a": "A2",
                  "b": "B2"
                },
                {
                  "tenant": "t",
                  "code": "3",
                  "a": "A3",
                  "b": "B3"
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddPartialResult_Should_DiscoverLaterKeys_When_FirstSourceKeyIsNullOrFirstTargetKeyIsAbsent(
        bool reverseWrites)
    {
        // arrange
        var first = ("A", """
            {"data":{"items":[
              {"id":"1","a":"A1"},{"id":"2","a":"A2"},{"id":"3","a":"A3"}
            ]}}
            """);
        var second = ("B", reverseWrites
            ? """
              {"data":{"items":[
                {"b":"B1"},{"id":"3","b":"B3"},{"id":"2","b":"B2"}
              ]}}
              """
            : """
              {"data":{"items":[
                {"id":null,"b":"B1"},{"id":"3","b":"B3"},{"id":"2","b":"B2"}
              ]}}
              """);

        // act
        var result = Merge(s_schema, "{ items { id a b } }", reverseWrites ? [second, first] : [first, second]);

        // assert
        result.MatchInlineSnapshot(reverseWrites
            ? """
              {
                "items": [
                  {
                    "id": "1",
                    "a": "A1",
                    "b": "B1"
                  },
                  {
                    "id": "3",
                    "a": "A3",
                    "b": "B3"
                  },
                  {
                    "id": "2",
                    "a": "A2",
                    "b": "B2"
                  }
                ]
              }
              """
            : """
              {
                "items": [
                  {
                    "id": null,
                    "a": "A1",
                    "b": "B1"
                  },
                  {
                    "id": "2",
                    "a": "A2",
                    "b": "B2"
                  },
                  {
                    "id": "3",
                    "a": "A3",
                    "b": "B3"
                  }
                ]
              }
              """);
    }

    [Fact]
    public void AddPartialResult_Should_DiscoverKeyIndependentlyPerType_When_FirstKeyOfOneTypeIsNull()
    {
        // act
        var result = Merge(
            s_interfaceSchema,
            "{ things { b ... on Car { id a } ... on Van { sku a } } }",
            ("A", """
                {"data":{"things":[
                  {"__typename":"Car","id":"1","a":"A1"},
                  {"__typename":"Car","id":"2","a":"A2"},
                  {"__typename":"Car","id":"3","a":"A3"},
                  {"__typename":"Van","sku":"4","a":"A4"}
                ]}}
                """),
            ("B", """
                {"data":{"things":[
                  {"__typename":"Van","sku":"4","b":"B4"},
                  {"__typename":"Car","id":null,"b":"B1"},
                  {"__typename":"Car","id":"3","b":"B3"},
                  {"__typename":"Car","id":"2","b":"B2"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "things": [
                {
                  "b": "B1",
                  "id": null,
                  "a": "A1"
                },
                {
                  "b": "B2",
                  "id": "2",
                  "a": "A2"
                },
                {
                  "b": "B3",
                  "id": "3",
                  "a": "A3"
                },
                {
                  "b": "B4",
                  "sku": "4",
                  "a": "A4"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_CompareDecodedStringKeys_When_ListsUseDifferentEscaping()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id a b } }",
            ("A", """{"data":{"items":[{"id":"a","a":"Aa"},{"id":"b","a":"Ab"}]}}"""),
            ("B", """{"data":{"items":[{"id":"\u0062","b":"Bb"},{"id":"\u0061","b":"Ba"}]}}"""));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": "\u0061",
                  "a": "Aa",
                  "b": "Ba"
                },
                {
                  "id": "\u0062",
                  "a": "Ab",
                  "b": "Bb"
                }
              ]
            }
            """);
    }

    [Fact]
    public void AddPartialResult_Should_PreferFirstSharedKey_When_FirstPairHasOnlySecondKey()
    {
        // act
        var result = Merge(
            s_schema,
            "{ items { id sku a b } }",
            ("A", """
                {"data":{"items":[
                  {"sku":"K0","a":"A0"},{"id":"1","sku":"K1","a":"A1"},{"id":"2","sku":"K2","a":"A2"}
                ]}}
                """),
            ("B", """
                {"data":{"items":[
                  {"id":null,"sku":"K0","b":"B0"},{"id":"2","sku":"K1","b":"B2"},{"id":"1","sku":"K2","b":"B1"}
                ]}}
                """));

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "items": [
                {
                  "id": null,
                  "sku": "K0",
                  "a": "A0",
                  "b": "B0"
                },
                {
                  "id": "1",
                  "sku": "K2",
                  "a": "A1",
                  "b": "B1"
                },
                {
                  "id": "2",
                  "sku": "K1",
                  "a": "A2",
                  "b": "B2"
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("sku", "a", "a")]
    [InlineData("id", "a", "\\u0061")]
    [InlineData("id", "\\u0061b", "a\\u0062")]
    public void BuildResult_Should_NotAllocate_When_ListKeysAreAligned(string field, string left, string right)
    {
        // arrange
        var plan = PlanOperation(s_schema, "{ items { id sku a b } }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(node => node.SchemaName!);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena, s_schema, DefaultErrorHandler.Default, plan.Operation, ErrorHandlingMode.Propagate,
            default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
        var completion = new ValueCompletion(store, 16);
        completion.Initialize(s_schema, DefaultErrorHandler.Default, ErrorHandlingMode.Propagate);
        var a = Encoding.UTF8.GetBytes($$"""
            {"items":[{"{{field}}":"{{left}}","a":"A1"},{"{{field}}":"2","a":"A2"}]}
            """);
        var b = Encoding.UTF8.GetBytes($$"""
            {"items":[{"{{field}}":"{{right}}","b":"B1"},{"{{field}}":"2","b":"B2"}]}
            """);
        var first = SourceResultDocument.Parse(sourceArena, a, a.Length).Root;
        var second = SourceResultDocument.Parse(sourceArena, b, b.Length).Root;
        var firstSelections = nodes["A"].ResultSelectionSet;
        var secondSelections = nodes["B"].ResultSelectionSet;
        var target = store.Result.Data;
        for (var i = 0; i < 1_000; i++)
        {
            completion.BuildResult(first, target, null, firstSelections);
            completion.BuildResult(second, target, null, secondSelections);
        }

        // act
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1_000; i++)
        {
            completion.BuildResult(first, target, null, firstSelections);
            completion.BuildResult(second, target, null, secondSelections);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // assert
        Assert.Equal(0, allocated);
        var items = target.GetProperty("items");
        Assert.Equal("A1/B1", $"{items[0].GetProperty("a").GetString()}/{items[0].GetProperty("b").GetString()}");
        Assert.Equal("A2/B2", $"{items[1].GetProperty("a").GetString()}/{items[1].GetProperty("b").GetString()}");
    }

    private static string Merge(
        FusionSchemaDefinition schema,
        string operation,
        params (string Schema, string Payload)[] results)
        => Merge(schema, operation, includeFlags: 0, results);

    private static string Merge(
        FusionSchemaDefinition schema,
        string operation,
        ulong includeFlags,
        params (string Schema, string Payload)[] results)
    {
        var plan = PlanOperation(schema, operation);
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(node => node.SchemaName!);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            new ConditionFlags(includeFlags),
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        foreach (var (schemaName, payload) in results)
        {
            var bytes = Encoding.UTF8.GetBytes(payload);
            var document = SourceResultDocument.Parse(sourceArena, bytes, bytes.Length);
            var result = new SourceSchemaResult(CompactPath.Root, document);
            store.AddPartialResult(
                SelectionPath.Root,
                result,
                nodes[schemaName].ResultSelectionSet,
                result.HasErrors);
        }

        store.FinalizePocketedErrors();

        using var buffer = new PooledArrayWriter();
        store.Result.Data.WriteTo(buffer, indented: true);
        var errors = store.Errors?.Select(error => $"{error.Message} at {error.Path?.Print()}") ?? [];
        return string.Join(Environment.NewLine, [Encoding.UTF8.GetString(buffer.WrittenSpan), .. errors]);
    }
}
