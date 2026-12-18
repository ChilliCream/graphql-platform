using System.Buffers;
using BenchmarkDotNet.Attributes;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using Microsoft.Extensions.ObjectPool;
using NamedTypeNode = HotChocolate.Language.NamedTypeNode;

namespace HotChocolate.Fusion.Execution.Benchmarks;

[MemoryDiagnoser]
public class RequirementReadBindingBenchmark : FusionBenchmarkBase
{
    private readonly ArrayBufferWriter<byte> _output = new(64);
    private MemoryArena _arena = null!;
    private CompositeResultDocument _document = null!;
    private FusionSchemaDefinition _schema = null!;
    private CompositeResultElement _element;
    private JsonWriter _writer = null!;
    private OperationRequirement _bound = null!;
    private OperationRequirement _ordinary = null!;

    [Params(10, 1000)]
    public int Elements { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _schema = CreateFusionSchema();
        var compiler = new OperationCompiler(
            _schema,
            new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
                new DefaultPooledObjectPolicy<
                    OrderedDictionary<string, List<FieldSelectionNode>>>()));
        var operation = compiler.Compile("id", "hash", "hash",
            (OperationDefinitionNode)Utf8GraphQLParser.Parse(
                """
                { selected: productById(id: "1") { dimension { height } } }
                """).Definitions[0]);

        _arena = new MemoryArena();
        _document = new CompositeResultDocument(_arena, operation, includeFlags: 0);
        _element = _document.Data;
        var product = operation.RootSelectionSet.Selections[0];
        var productSet = operation.GetSelectionSet(product);
        var selected = _element.GetProperty("selected"u8);
        selected.SetObjectValue(productSet);
        var dimension = selected.GetProperty("dimension"u8);
        dimension.SetObjectValue(operation.GetSelectionSet(productSet.Selections[0]));
        var payload = "42"u8.ToArray();
        var source = SourceResultDocument.Parse(_arena, payload, payload.Length);
        dimension.GetProperty("height"u8).SetLeafValue(source.Root);

        _bound = new OperationRequirement("req", new NamedTypeNode("Int"), SelectionPath.Root,
            new FieldSelectionMapParser("productById(id: \"1\").dimension.height").Parse(), [])
            .BindIfSupported(operation, "Query");
        _ordinary = new OperationRequirement("req", new NamedTypeNode("Int"), SelectionPath.Root,
            new FieldSelectionMapParser("selected.dimension.height").Parse(), []);
        _writer = new JsonWriter(_output, default);

        if (_bound.ReadBindings is null || !Map(_bound) || !Map(_ordinary))
        {
            throw new InvalidOperationException("Both requirements must map to the same value.");
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _document.Dispose();
        _arena.Dispose();
    }

    [Benchmark]
    public int Bound() => Run(_bound);

    [Benchmark(Baseline = true)]
    public int Ordinary() => Run(_ordinary);

    private int Run(OperationRequirement requirement)
    {
        var length = 0;
        for (var i = 0; i < Elements; i++)
        {
            _output.Clear();
            _writer.Reset(_output);
            if (ResultDataMapper.TryMap(_element, requirement, _schema, [], _writer))
            {
                length += _output.WrittenCount;
            }
        }

        return length;
    }

    private bool Map(OperationRequirement requirement)
    {
        _output.Clear();
        _writer.Reset(_output);
        return ResultDataMapper.TryMap(_element, requirement, _schema, [], _writer)
            && _output.WrittenSpan.SequenceEqual("42"u8);
    }
}
