using System.Buffers;
using System.Text;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.ApolloFederation;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Results;

public sealed class LiveRepresentationPathTests : FusionTestBase
{
    private const string Schema =
        """
        # name: orders
        type Query { boxes: [Box!]! }
        type Box { sku: ID!, data: Foo, parts: [Dims], wrapper: Wrapper }
        type Wrapper { data: Foo }
        interface Foo { common: Int }
        type Baz implements Foo { common: Int, dims: Dims }
        type Qux implements Foo { common: Int, qux: Int, dims: Dims }
        type Dims { w: Int, h: Int, details: Details, items: [Details] }
        type Details { w: Int, h: Int }
        """;

    [Theory]
    [InlineData(0, false, false, false)]
    [InlineData(0, true, false, false)]
    [InlineData(0, false, true, false)]
    [InlineData(0, true, true, false)]
    [InlineData(0, false, false, true)]
    [InlineData(0, true, false, true)]
    [InlineData(1, false, false, false)]
    [InlineData(1, true, false, false)]
    [InlineData(1, false, true, false)]
    [InlineData(1, true, true, false)]
    [InlineData(1, false, false, true)]
    [InlineData(1, true, false, true)]
    [InlineData(2, false, false, false)]
    [InlineData(2, true, false, false)]
    [InlineData(2, false, true, false)]
    [InlineData(2, true, true, false)]
    [InlineData(2, false, false, true)]
    [InlineData(2, true, false, true)]
    public void CreateRepresentationVariableValue_Should_FilterLeafPaths_When_TypedPathsShareDescendants(
        int depth,
        bool reverse,
        bool includeInactiveNull,
        bool omitApplicableLeaf)
    {
        // arrange
        var path = depth == 1 ? "details." : "";
        var wPath = depth == 2 ? "items[{w}]" : path + "w";
        var hPath = depth == 2 ? "items[{h}]" : path + "h";
        var map = "{ fromBaz: data<Baz>.dims." + wPath + " fromQux: data<Qux>.dims." + hPath + " }";
        var descendants = depth switch { 1 => "details { w h }", 2 => "items { w h }", _ => "w h" };
        var query = "{ boxes { sku data { __typename ... on Baz { dims { " + descendants
            + " } } ... on Qux { dims { " + descendants + " } } } } }";
        var quxFields = omitApplicableLeaf ? "" : "\"h\":2";
        var baz = Box("baz", "Baz", depth, includeInactiveNull ? "\"w\":1,\"h\":null" : "\"w\":1");
        var qux = Box("qux", "Qux", depth, includeInactiveNull ? "\"w\":null," + quxFields : quxFields);
        var expectedBaz = Box("baz", "Baz", depth, "\"w\":1", representation: true);
        var expectedQux = Box("qux", "Qux", depth, "\"h\":2", representation: true);
        var expected = omitApplicableLeaf ? expectedBaz : reverse ? $"{expectedQux},{expectedBaz}"
            : $"{expectedBaz},{expectedQux}";

        // act
        var actual = Project(Schema, query, reverse ? [qux, baz] : [baz, qux],
            [("input", new NamedTypeNode("String"), map)]);

        // assert
        actual.MatchInlineSnapshot($$"""{"representations":[{{expected}}]}""");
    }

    [Theory]
    [InlineData("{ qux: data<Qux>.qux }", "{}")]
    [InlineData("{ common: data.common }", "{\"common\":null}")]
    [InlineData("{ common: data.common qux: data<Qux>.qux }", "{\"common\":null}")]
    [InlineData("{ qux: data<Qux>.qux common: data.common }", "{\"common\":null}")]
    public void CreateRepresentationVariableValue_Should_OmitTypeConditionedChildren_When_TheObjectIsNull(
        string map,
        string expected)
    {
        // arrange
        const string query = "{ boxes { sku data { __typename common ... on Qux { qux } } } }";
        const string box = """{"sku":"nil","data":null}""";

        // act
        var actual = Project(Schema, query, [box], [("input", new NamedTypeNode("String"), map)]);

        // assert
        actual.MatchInlineSnapshot($$"""{"representations":[{"__typename":"Box","sku":"nil","data":{{expected}}}]}""");
    }

    [Theory]
    [InlineData("{ common: wrapper.data.common }", "{\"common\":null}")]
    [InlineData("{ qux: wrapper.data<Qux>.qux }", "{}")]
    [InlineData("{ common: wrapper.data.common qux: wrapper.data<Qux>.qux }", "{\"common\":null}")]
    [InlineData("{ qux: wrapper.data<Qux>.qux common: wrapper.data.common }", "{\"common\":null}")]
    public void CreateRepresentationVariableValue_Should_OmitTypeConditionedDescendants_When_AncestorIsNull(
        string map,
        string expected)
    {
        // arrange
        const string query = "{ boxes { sku wrapper { data { __typename common ... on Qux { qux } } } } }";
        const string box = """{"sku":"nil","wrapper":null}""";

        // act
        var actual = Project(Schema, query, [box], [("input", new NamedTypeNode("String"), map)]);

        // assert
        actual.MatchInlineSnapshot($$$"""
            {"representations":[{"__typename":"Box","sku":"nil","wrapper":{"data":{{{expected}}}}}]}
            """);
    }

    [Fact]
    public void CreateRepresentationVariableValue_Should_KeepEmptyEnvelope_When_NullAncestorHas129TypedPaths()
    {
        // arrange
        var fields = Enumerable.Range(1, 129).Select(i => $"leaf{i}").ToArray();
        var definitions = string.Join(' ', fields.Select(field => $"{field}: Int"));
        var schema = $"{Schema}\nextend type Qux {{ {definitions} }}";
        var query = "{ boxes { sku wrapper { data { __typename ... on Qux { "
            + string.Join(' ', fields) + " } } } } }";
        var map = "{ " + string.Join(' ', fields.Select(field => $"{field}: wrapper.data<Qux>.{field}")) + " }";
        const string box = """{"sku":"nil","wrapper":null}""";

        // act
        var actual = Project(schema, query, [box], [("input", new NamedTypeNode("String"), map)]);

        // assert
        actual.MatchInlineSnapshot("""
            {"representations":[{"__typename":"Box","sku":"nil","wrapper":{"data":{}}}]}
            """);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateRepresentationVariableValue_Should_RejectNullListItems_When_AnyElementInputIsNonNull(bool reverse)
    {
        // arrange
        const string query = "{ boxes { sku parts { w h } } }";
        const string box = """{"sku":"nil","parts":[null]}""";
        var relaxed = ("w", (ITypeNode)new ListTypeNode(new NamedTypeNode("Input")), "parts[{w}]");
        var strict = ("h", (ITypeNode)new ListTypeNode(new NonNullTypeNode(new NamedTypeNode("Input"))), "parts[{h}]");

        // act
        var actual = Project(Schema, query, [box], reverse ? [strict, relaxed] : [relaxed, strict]);

        // assert
        Assert.Equal(string.Empty, actual);
    }

    private static string Box(string sku, string type, int depth, string fields, bool representation = false)
    {
        var dims = depth switch
        {
            1 => "{\"details\":{" + fields + "}}",
            2 => "{\"items\":[{" + fields + "}]}",
            _ => "{" + fields + "}"
        };
        var typeName = representation ? "\"__typename\":\"Box\"," : "";
        return "{" + typeName + $$$"""
            "sku":"{{{sku}}}","data":{"__typename":"{{{type}}}","dims":{{{dims}}}}}
            """;
    }

    private static string Project(
        string schemaText,
        string query,
        string[] boxes,
        (string Key, ITypeNode Type, string Map)[] maps)
    {
        var target = SelectionPath.Root.AppendField("boxes");
        var schema = ComposeSchema(schemaText);
        var plan = PlanOperation(schema, query);
        OperationRequirement[] requirements =
        [
            new("sku", new NamedTypeNode("ID"), target, new FieldSelectionMapParser("sku").Parse(), [], null),
            .. maps.Select(map => new OperationRequirement(
                map.Key, map.Type, target, new FieldSelectionMapParser(map.Map).Parse(), [], null))
        ];
        var source = OperationSourceText.Create("Boxes", OperationType.Query,
            Utf8GraphQLParser.Parse("{ _entities(representations: []) { ... on Box { sku } } }"));
        var shape = RepresentationShapeBuilder.BuildShapes(
            source, "Box", target, requirements, ResultSelectionSet.Create(new SelectionSetNode([])), schema).Live;
        var body = Encoding.UTF8.GetBytes($$$"""{"data":{"boxes":[{{{string.Join(',', boxes)}}}]}}""");
        using var arena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(arena, schema, DefaultErrorHandler.Default, plan.Operation, ErrorHandlingMode.Propagate,
            includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
        var node = (OperationExecutionNode)plan.RootNodes.Single();
        var document = SourceResultDocument.Parse(sourceArena, body, body.Length);
        Assert.True(store.AddPartialResults(SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)], node.ResultSelectionSet, containsErrors: false));
        var result = store.CreateRepresentationVariableValue(target, [], requirements, shape, "Box", "representations");
        return Encoding.UTF8.GetString(result.Value.AsSequence().ToArray());
    }
}
