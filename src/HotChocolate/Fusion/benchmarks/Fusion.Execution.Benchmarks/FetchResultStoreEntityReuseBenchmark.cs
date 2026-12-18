using System.Text.Json;
using BenchmarkDotNet.Attributes;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Benchmarks;

/// <summary>
/// Measures variable creation for a lookup whose target products are already present
/// elsewhere in the result, with and without an unrelated pending shared null.
/// </summary>
[MemoryDiagnoser]
[Config(typeof(FetchResultStoreMergeBenchmark.InProcessConfig))]
public class FetchResultStoreEntityReuseBenchmark
{
    private const int StoreCount = 64;
    private static readonly SelectionPath[] s_targets = [SelectionPath.Root.AppendField("targets")];
    private static readonly OperationRequirement[] s_requirements =
    [
        new OperationRequirement(
            "__fusion_1_id",
            new NonNullTypeNode(new NamedTypeNode("ID")),
            SelectionPath.Root,
            new FieldSelectionMapParser("id").Parse(),
            [],
            null)
    ];

    private readonly FetchResultStore[] _stores = new FetchResultStore[StoreCount];
    private readonly MemoryArena[] _arenas = new MemoryArena[StoreCount];
    private Operation _operation = null!;
    private ResultSelectionSet _selections = null!;
    private EntityReuseCandidateList _candidates = null!;
    private byte[] _payload = null!;

    [Params(1, 100)]
    public int EntityCount { get; set; }

    [Params(false, true)]
    public bool PendingSharedNull { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var plan = FetchResultStoreScenario.PlanOperation(
            FetchResultStoreScenario.Schema,
            "{ targets:products { id name } producers:products { id name } catalog { title version } }");
        _operation = plan.Operation;
        _selections = plan.RootNodes.OfType<OperationExecutionNode>()
            .Single(node => node.SchemaName == "products").ResultSelectionSet;
        _candidates = new EntityReuseCandidateList(
            [SelectionPath.Root.AppendField("producers")],
            ["name"],
            ["id"],
            [Layout("targets"), Layout("producers")]);

        var ids = Enumerable.Range(0, EntityCount).Select(i => $"p{i}").ToArray();
        _payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            data = new
            {
                targets = ids.Select(id => new { id }),
                producers = ids.Select(id => new { id, name = "Product" }),
                catalog = PendingSharedNull ? null : new { title = "Catalog" }
            }
        });

        for (var i = 0; i < StoreCount; i++)
        {
            _stores[i] = new FetchResultStore();
        }

        EntityReuseLayout Layout(string field)
        {
            var root = _operation.RootSelectionSet.Selections.ToArray().Single(s => s.ResponseName == field);
            var set = _operation.GetSelectionSet(root);
            var fields = set.Selections;
            return new EntityReuseLayout(
                set.Id,
                [CompositeResultDocument.GetValueRowOffset(set, fields[0])],
                [CompositeResultDocument.GetValueRowOffset(set, fields[1])]);
        }
    }

    [IterationSetup]
    public void Prepare()
    {
        for (var i = 0; i < StoreCount; i++)
        {
            var arena = _arenas[i] = new MemoryArena();
            var store = _stores[i];
            store.Initialize(
                arena,
                FetchResultStoreScenario.Schema,
                DefaultErrorHandler.Default,
                _operation,
                ErrorHandlingMode.Propagate,
                includeFlags: default,
                deferFlags: default,
                pathSegmentLocalPoolCapacity: 16);
            var document = SourceResultDocument.Parse(arena, _payload, _payload.Length);
            var source = new SourceSchemaResult(CompactPath.Root, document);
            store.AddPartialResult(SelectionPath.Root, source, _selections, containsErrors: false);
        }
    }

    [Benchmark(OperationsPerInvoke = StoreCount)]
    public int CreateVariableValueSets()
    {
        var reused = 0;
        foreach (var store in _stores)
        {
            store.CreateVariableValueSets(s_targets, [], s_requirements, _candidates, out var count);
            reused += count;
        }

        return reused;
    }

    [IterationCleanup]
    public void Clean()
    {
        for (var i = 0; i < StoreCount; i++)
        {
            _stores[i].Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
            _arenas[i].Dispose();
        }
    }

    [GlobalCleanup]
    public void DisposeStores()
    {
        foreach (var store in _stores)
        {
            store.Dispose();
        }
    }
}
