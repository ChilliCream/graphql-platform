using System.Buffers;
using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using HotChocolate.Types;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Execution.Results;

public sealed class ResultDataMapperTests : FusionTestBase
{
    [Theory]
    [InlineData("""{"item":{"__typename":"A","value":1,"chosenA":42}}""")]
    [InlineData("""{"item":{"__typename":"B","value":1,"chosenB":42}}""")]
    public void TryMap_Should_ReadAliasMatchingArguments_When_ParentTypeVaries(string data)
    {
        // arrange
        const string operation =
            """
            {
              item {
                value(n: 1)
                ... on A { chosenA: value(n: 2) }
                ... on B { chosenB: value(n: 2) }
              }
            }
            """;

        // act
        var (mapped, written) = Map(operation, "item.value(n: 2)", data);

        // assert
        Assert.True(mapped);
        Assert.Equal("42", written);
    }

    [Theory]
    [InlineData("""{"item":{"__typename":"A","value":1,"chosenA":42}}""", true, "42")]
    [InlineData("""{"item":{"__typename":"B","value":1,"chosenB":42}}""", false, "")]
    public void TryMap_Should_ReadOnlyMatchingType_When_PathHasTypeCondition(
        string data, bool expectedMapped, string expectedWritten)
    {
        // arrange
        const string operation =
            """
            {
              item {
                value(n: 1)
                ... on A { chosenA: value(n: 2) }
                ... on B { chosenB: value(n: 2) }
              }
            }
            """;

        // act
        var (mapped, written) = Map(operation, "item<A>.value(n: 2)", data);

        // assert
        Assert.Equal(expectedMapped, mapped);
        Assert.Equal(expectedWritten, written);
    }

    [Fact]
    public void TryMap_Should_ReadAliasedField_When_ObjectFieldIsShorthand()
    {
        // arrange
        const string operation =
            """
            {
              item {
                value(n: 1)
                chosen: value
              }
            }
            """;

        // act
        var (mapped, written) = Map(
            operation,
            "item.{ value }",
            """{"item":{"__typename":"A","value":1,"chosen":42}}""");

        // assert
        Assert.True(mapped);
        Assert.Equal("""{"value":42}""", written);
    }

    [Theory]
    [InlineData(
        """{"item":{"__typename":"B","child":{"__typename":"A","child":"""
        + """{"__typename":"B","value":1,"deep":42}}}}""",
        true,
        "42")]
    [InlineData(
        """{"item":{"__typename":"B","child":{"__typename":"A","child":"""
        + """{"__typename":"A","value":1}}}}""",
        false,
        "")]
    [InlineData(
        """{"item":{"__typename":"A"}}""",
        false,
        "")]
    public void TryMap_Should_ApplyEveryTypeCondition_When_PathHasThreeTypedSegments(
        string data, bool expectedMapped, string expectedWritten)
    {
        // arrange
        const string operation =
            """
            {
              item {
                __typename
                ... on B {
                  child {
                    __typename
                    ... on A {
                      child {
                        __typename
                        value(n: 1)
                        ... on B { deep: value(n: 4) }
                      }
                    }
                  }
                }
              }
            }
            """;

        // act
        var (mapped, written) = Map(
            operation,
            "item<B>.child<A>.child<B>.value(n: 4)",
            data);

        // assert
        Assert.Equal(expectedMapped, mapped);
        Assert.Equal(expectedWritten, written);
    }

    [Theory]
    [InlineData("""{"item":{"__typename":"A","two":42}}""", "42")]
    [InlineData("""{"item":{"__typename":"B","child":{"__typename":"A","three":7}}}""", "7")]
    public void TryMap_Should_ReadMatchingBranch_When_MapIsChoice(
        string data, string expectedWritten)
    {
        // arrange
        const string operation =
            """
            {
              item {
                ... on A { two: value(n: 2) }
                ... on B { child { three: value(n: 3) } }
              }
            }
            """;

        // act
        var (mapped, written) = Map(
            operation,
            "item<A>.value(n: 2) | item<B>.child.value(n: 3)",
            data);

        // assert
        Assert.True(mapped);
        Assert.Equal(expectedWritten, written);
    }

    [Fact]
    public void TryMap_Should_ReadAliasedField_When_ShorthandHasArguments()
    {
        // arrange
        const string operation =
            """
            {
              item {
                child {
                  value(n: 1)
                  three: value(n: 3)
                }
              }
            }
            """;

        // act
        var (mapped, written) = Map(
            operation,
            "item.child.{ value(n: 3) }",
            """{"item":{"__typename":"A","child":{"__typename":"B","value":1,"three":5}}}""");

        // assert
        Assert.True(mapped);
        Assert.Equal("""{"value":5}""", written);
    }

    [Fact]
    public void TryMap_Should_NotMap_When_ReadIsNotSelected()
    {
        // arrange
        const string operation =
            """
            {
              item {
                value(n: 1)
              }
            }
            """;

        // act
        var (mapped, written) = Map(
            operation,
            "item.value(n: 9)",
            """{"item":{"__typename":"A","value":1}}""");

        // assert
        Assert.False(mapped);
        Assert.Equal("", written);
    }

    [Fact]
    public void TryMap_Should_ReadAliasPerElement_When_PathIsList()
    {
        // arrange
        const string operation =
            """
            {
              items {
                value(n: 1)
                two: value(n: 2)
              }
            }
            """;

        // act
        var (mapped, written) = Map(
            operation,
            "items[value(n: 2)]",
            """
            {"items":[
              {"__typename":"A","value":1,"two":3},
              null,
              {"__typename":"B","value":1,"two":4}]}
            """,
            "[Int]");

        // assert
        Assert.True(mapped);
        Assert.Equal("[3,null,4]", written);
    }

    private (bool Mapped, string Written) Map(
        string operationText,
        string map,
        string data,
        string type = "Int")
    {
        var schema = ComposeSchema(
            """
            # name: test
            type Query { item: Item items: [Item] }
            interface Item { value(n: Int): Int child: Item }
            type A implements Item { value(n: Int): Int child: Item }
            type B implements Item { value(n: Int): Int child: Item }
            """);
        var compiler = new OperationCompiler(
            schema,
            new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
                new DefaultPooledObjectPolicy<
                    OrderedDictionary<string, List<FieldSelectionNode>>>()));
        var definition = (OperationDefinitionNode)Utf8GraphQLParser
            .Parse(operationText)
            .Definitions[0];
        var operation = compiler.Compile("id", "hash", "hash", definition);
        var requirement = new OperationRequirement(
                "req",
                Utf8GraphQLParser.Syntax.ParseTypeReference(type),
                SelectionPath.Root,
                new FieldSelectionMapParser(map).Parse(),
                [])
            .BindIfSupported(operation, "Item");
        using var arena = new MemoryArena();
        using var document = new CompositeResultDocument(arena, operation, includeFlags: 0);
        var payload = Encoding.UTF8.GetBytes(data);
        using var source = SourceResultDocument.Parse(arena, payload, payload.Length);
        WriteObject(operation, schema, document.Data, operation.RootSelectionSet, source.Root);
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(buffer, default);

        var mapped = ResultDataMapper.TryMap(document.Data, requirement, schema, [], writer);

        return (mapped, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    private static void WriteObject(
        Operation operation,
        ISchemaDefinition schema,
        CompositeResultElement target,
        SelectionSet selectionSet,
        SourceResultElement source)
    {
        foreach (var selection in selectionSet.Selections)
        {
            if (source.TryGetProperty(selection.ResponseName, out var value))
            {
                var property = target.GetProperty(selection.ResponseName);
                WriteValue(operation, schema, property, selection, value);
            }
        }
    }

    private static void WriteValue(
        Operation operation,
        ISchemaDefinition schema,
        CompositeResultElement target,
        Selection selection,
        SourceResultElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                target.SetNullValue();
                break;

            case JsonValueKind.Array:
                target.SetArrayValue(value.GetArrayLength());
                var targets = target.EnumerateArray();
                foreach (var item in value.EnumerateArray())
                {
                    targets.MoveNext();
                    WriteValue(operation, schema, targets.Current, selection, item);
                }

                break;

            case JsonValueKind.Object:
                var typeName = value.GetProperty("__typename").GetString()!;
                var selectionSet = operation.GetSelectionSet(
                    selection, schema.Types.GetType<IComplexTypeDefinition>(typeName));
                target.SetObjectValue(selectionSet);
                WriteObject(operation, schema, target, selectionSet, value);
                break;

            default:
                target.SetLeafValue(value);
                break;
        }
    }
}
