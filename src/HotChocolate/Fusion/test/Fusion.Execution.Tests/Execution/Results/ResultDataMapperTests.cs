using System.Buffers;
using System.Text;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using HotChocolate.Types;
using Microsoft.Extensions.ObjectPool;
using NamedTypeNode = HotChocolate.Language.NamedTypeNode;

namespace HotChocolate.Fusion.Execution.Results;

public sealed class ResultDataMapperTests : FusionTestBase
{
    [Theory]
    [InlineData("A", "chosenA")]
    [InlineData("B", "chosenB")]
    public void TryMap_Should_ReadAliasMatchingArguments_When_ParentTypeVaries(
        string parentType, string responseKey)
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
        var (mapped, written) = Map(operation, "item.value(n: 2)", parentType, responseKey);

        // assert
        Assert.True(mapped);
        Assert.Equal("42", written);
    }

    [Theory]
    [InlineData("A", true, "42")]
    [InlineData("B", false, "")]
    public void TryMap_Should_ReadOnlyMatchingType_When_PathHasTypeCondition(
        string parentType, bool expectedMapped, string expectedWritten)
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
        var responseKey = parentType == "A" ? "chosenA" : "chosenB";

        // act
        var (mapped, written) = Map(operation, "item<A>.value(n: 2)", parentType, responseKey);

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
        var (mapped, written) = Map(operation, "item.{ value }", "A", "chosen");

        // assert
        Assert.True(mapped);
        Assert.Equal("""{"value":42}""", written);
    }

    private (bool Mapped, string Written) Map(
        string operationText,
        string map,
        string parentType,
        string responseKey)
    {
        var schema = ComposeSchema(
            """
            # name: test
            type Query { item: Item }
            interface Item { value(n: Int): Int }
            type A implements Item { value(n: Int): Int }
            type B implements Item { value(n: Int): Int }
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
                new NamedTypeNode("Int"),
                SelectionPath.Root,
                new FieldSelectionMapParser(map).Parse(),
                [])
            .BindIfSupported(operation, "Item");
        using var arena = new MemoryArena();
        using var document = new CompositeResultDocument(arena, operation, includeFlags: 0);
        var item = document.Data.GetProperty("item"u8);
        var itemType = schema.Types.GetType<IComplexTypeDefinition>(parentType);
        item.SetObjectValue(
            operation.GetSelectionSet(operation.RootSelectionSet.Selections[0], itemType));
        var payload = "[1,42]"u8.ToArray();
        using var source = SourceResultDocument.Parse(arena, payload, payload.Length);
        var values = source.Root.EnumerateArray();
        values.MoveNext();
        item.GetProperty("value"u8).SetLeafValue(values.Current);
        values.MoveNext();
        item.GetProperty(responseKey).SetLeafValue(values.Current);
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(buffer, default);

        var mapped = ResultDataMapper.TryMap(document.Data, requirement, schema, [], writer);

        return (mapped, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }
}
