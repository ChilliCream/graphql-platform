using System.Buffers;
using System.Text;
using System.Text.Json;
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

public sealed class LiveRepresentationShapeTests : FusionTestBase
{
    [Theory]
    [InlineData("parts[{ w: dims.w }]", false)]
    [InlineData("parts[{ w: <Bolt>.dims.w }]", true)]
    public void BuildShapes_Should_KeepReadsOnlyInConditionalSubtree_When_MergingListRequirements(
        string map,
        bool conditional)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            type Query { crates: [Crate!]! }
            type Crate { sku: ID!, parts: [Piece!]! }
            interface Piece { h: Int!, dims: Dims }
            type Bolt implements Piece { h: Int!, dims: Dims }
            type Dims { w: Int }
            """);
        var operation = Utf8GraphQLParser.Parse("{ _entities(representations: []) { ... on Crate { sku } } }");
        var source = OperationSourceText.Create("Parts", OperationType.Query, operation);
        OperationRequirement[] requirements =
        [
            new("sku", new NamedTypeNode("ID"), SelectionPath.Root,
                new FieldSelectionMapParser("sku").Parse(), [], null),
            new("h", new NamedTypeNode("String"), SelectionPath.Root,
                new FieldSelectionMapParser("parts[{ h: h }]").Parse(), [], null),
            new("w", new NamedTypeNode("String"), SelectionPath.Root,
                new FieldSelectionMapParser(map).Parse(), [], null)
        ];

        // act
        var shape = RepresentationShapeBuilder.BuildShapes(
            source, "Crate", SelectionPath.Root, requirements, ResultSelectionSet.Create(new SelectionSetNode([])),
            schema).Live;

        // assert
        Assert.Equal(["sku", "parts", "h", "dims", "w"], Flatten(shape).Select(n => n.Name));
        Assert.Equal(conditional ? ["dims", "w"] : [], Flatten(shape).Where(n => !n.Reads.IsEmpty).Select(n => n.Name));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CreateRepresentationVariableValue_Should_WriteOnlyApplicableSiblings_When_OneRequirementReadsBothTypes(
        bool reverse,
        bool omitQuxValue)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            type Query { boxes: [Box!]! }
            type Box { data: Foo }
            interface Foo { common: Int }
            type Baz implements Foo { common: Int, baz: Int }
            type Qux implements Foo { common: Int, qux: Int }
            """);
        var plan = PlanOperation(schema,
            "{ boxes { data { __typename common ... on Baz { baz } ... on Qux { qux } } } }");
        var target = SelectionPath.Root.AppendField("boxes");
        OperationRequirement[] requirements = [new(
            "input", new NamedTypeNode("String"), target,
            new FieldSelectionMapParser("{ common: data.common baz: data<Baz>.baz qux: data<Qux>.qux }").Parse(),
            [], null)];
        var source = OperationSourceText.Create("Boxes", OperationType.Query,
            Utf8GraphQLParser.Parse("{ _entities(representations: []) { ... on Box { __typename } } }"));
        var shape = RepresentationShapeBuilder.BuildShapes(
            source, "Box", target, requirements, ResultSelectionSet.Create(new SelectionSetNode([])), schema).Live;
        const string baz = """{"data":{"__typename":"Baz","common":1,"baz":2}}""";
        var qux = omitQuxValue
            ? """{"data":{"__typename":"Qux","common":3}}"""
            : """{"data":{"__typename":"Qux","common":3,"qux":4}}""";
        var boxes = reverse ? $"{qux},{baz}" : $"{baz},{qux}";
        var body = Encoding.UTF8.GetBytes($$$"""{"data":{"boxes":[{{{boxes}}}]}}""");
        using var arena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(arena, schema, DefaultErrorHandler.Default, plan.Operation, ErrorHandlingMode.Propagate,
            includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
        var node = (OperationExecutionNode)plan.RootNodes.Single();
        var document = SourceResultDocument.Parse(sourceArena, body, body.Length);
        Assert.True(store.AddPartialResults(SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)], node.ResultSelectionSet, containsErrors: false));

        // act
        var result = store.CreateRepresentationVariableValue(target, [], requirements, shape, "Box", "representations");

        // assert
        using var json = JsonDocument.Parse(result.Value.AsSequence().ToArray());
        var entries = json.RootElement.GetProperty("representations").EnumerateArray()
            .Select(entry => entry.GetProperty("data").GetRawText());
        const string bazRepresentation = """{"__typename":"Baz","common":1,"baz":2}""";
        const string quxRepresentation = """{"__typename":"Qux","common":3,"qux":4}""";
        string[] expected = omitQuxValue ? [bazRepresentation]
            : reverse ? [quxRepresentation, bazRepresentation] : [bazRepresentation, quxRepresentation];
        Assert.Equal(expected, entries);
    }

    private static IEnumerable<RepresentationShapeNode> Flatten(IEnumerable<RepresentationShapeNode> level)
    {
        foreach (var node in level)
        {
            yield return node;
            if (!node.Nodes.IsDefault)
            {
                foreach (var child in Flatten(node.Nodes))
                {
                    yield return child;
                }
            }
        }
    }
}
