using System.Globalization;
using System.Text;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Execution.Rewriters;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Planning;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Execution.Benchmarks;

/// <summary>
/// The result shapes that <see cref="FetchResultStoreMergeBenchmark"/> merges and finalizes.
/// </summary>
public enum FetchResultStoreCase
{
    /// <summary>A single list fetch with leaves, lists and nested objects.</summary>
    FlatRoot,

    /// <summary>Eight populated nullable leaf fields per product.</summary>
    Leaves,

    /// <summary>The same leaf selections as <see cref="Leaves"/>, all null.</summary>
    NullLeaves,

    /// <summary>Both sources return a null shared parent with only nullable children.</summary>
    SharedOptionalNull,

    /// <summary>Both sources return a null shared parent with a required child.</summary>
    SharedRequiredNull,

    /// <summary>A list fetch and a lookup per entity that adds fields and a nested list.</summary>
    LookupBatch,

    /// <summary>A lookup batch where every entity appears twice in the list.</summary>
    LookupDuplicates,

    /// <summary>A shared value type that the list fetch and the lookups both fill.</summary>
    SharedObjectLookup,

    /// <summary>A shared list filled by three root fetches, the first source first.</summary>
    SharedList_AB,

    /// <summary>A shared list filled by three root fetches, the first source last.</summary>
    SharedList_BA,

    /// <summary>A union list with a lookup for one of its member types.</summary>
    AbstractList,

    /// <summary>Nullable leaves, objects and shared objects that sources return as null.</summary>
    LegitNulls,

    /// <summary><see cref="LookupDuplicates"/> while a shared field is null and pending.</summary>
    AfterPendingSharedNull,

    /// <summary>A shared object that one source returns as null and the lookups fill.</summary>
    SharedNullFilled,

    /// <summary>A shared object that a source nulls with an error for every entity.</summary>
    SharedNullWithErrors,

    /// <summary>Lookups that return null for entities with non-null fields.</summary>
    LookupReturnsNull,

    /// <summary><see cref="LookupReturnsNull"/> when null values do not propagate.</summary>
    LookupReturnsNull_NullMode,

    /// <summary>Lookups that return null with an error on the lookup field.</summary>
    FailedLookup,

    /// <summary><see cref="FailedLookup"/> when null values do not propagate.</summary>
    FailedLookup_NullMode,

    /// <summary>Lookups that return null with an error on a non-null field.</summary>
    ExplainedNull,

    /// <summary>Lookups that return null with an error on a nullable field.</summary>
    UnexplainedNull,

    /// <summary>A list fetch with an error for every item.</summary>
    ManyListErrors,

    /// <summary>A lookup batch whose request fails.</summary>
    WholeFetchFailure,

    /// <summary><see cref="WholeFetchFailure"/> when null values do not propagate.</summary>
    WholeFetchFailure_NullMode
}

/// <summary>
/// A planned operation with the source schema responses of each of its fetches, merged into
/// a set of <see cref="FetchResultStore"/> instances the same way the executor merges them.
/// </summary>
internal sealed class FetchResultStoreScenario : IDisposable
{
    private const int MaxRetainedLength = 256;

    private static readonly Lazy<FusionSchemaDefinition> s_schema = new(ComposeSchema);
    internal static FusionSchemaDefinition Schema => s_schema.Value;

    private readonly FusionSchemaDefinition _schema;
    private readonly Operation _operation;
    private readonly ErrorHandlingMode _mode;
    private readonly Fetch[] _fetches;
    private readonly FetchResultStore[] _stores;
    private readonly MemoryArena?[] _arenas;
    private readonly SourceSchemaResult[][][] _results;

    private FetchResultStoreScenario(
        FusionSchemaDefinition schema,
        Operation operation,
        ErrorHandlingMode mode,
        Fetch[] fetches,
        int storeCount)
    {
        _schema = schema;
        _operation = operation;
        _mode = mode;
        _fetches = fetches;
        _stores = new FetchResultStore[storeCount];
        _arenas = new MemoryArena?[storeCount];
        _results = new SourceSchemaResult[storeCount][][];

        for (var i = 0; i < storeCount; i++)
        {
            _stores[i] = new FetchResultStore();
            _results[i] = new SourceSchemaResult[fetches.Length][];
        }
    }

    /// <summary>
    /// Gets whether the case completes without errors.
    /// </summary>
    public static bool IsSuccessCase(FetchResultStoreCase @case)
        => @case
            is FetchResultStoreCase.FlatRoot
            or FetchResultStoreCase.Leaves
            or FetchResultStoreCase.NullLeaves
            or FetchResultStoreCase.SharedOptionalNull
            or FetchResultStoreCase.SharedRequiredNull
            or FetchResultStoreCase.LookupBatch
            or FetchResultStoreCase.LookupDuplicates
            or FetchResultStoreCase.SharedObjectLookup
            or FetchResultStoreCase.SharedList_AB
            or FetchResultStoreCase.SharedList_BA
            or FetchResultStoreCase.AbstractList
            or FetchResultStoreCase.LegitNulls
            or FetchResultStoreCase.AfterPendingSharedNull
            or FetchResultStoreCase.SharedNullFilled;

    /// <summary>
    /// Plans the case, records the result paths of its lookups and checks that every fetch
    /// merges, then creates <paramref name="storeCount"/> stores for the measured runs.
    /// </summary>
    public static FetchResultStoreScenario Create(
        FetchResultStoreCase @case,
        int entityCount,
        int storeCount)
    {
        var definition = CaseDefinition.Get(@case, entityCount);
        var schema = s_schema.Value;
        var plan = PlanOperation(schema, definition.Operation);
        var fetches = CreateFetches(schema, plan, definition);
        var scenario = new FetchResultStoreScenario(
            schema,
            plan.Operation,
            definition.Mode,
            fetches,
            storeCount);
        var outcome = scenario.Describe();

        if (IsSuccessCase(@case) == outcome.ErrorCount > 0)
        {
            throw new InvalidOperationException(
                $"The case {@case} reported {outcome.ErrorCount} errors: {outcome.Errors}");
        }

        return scenario;
    }

    /// <summary>
    /// Initializes every store and parses the responses it merges. When
    /// <paramref name="merge"/> is set the responses are merged as well.
    /// </summary>
    public void Prepare(bool merge)
    {
        for (var i = 0; i < _stores.Length; i++)
        {
            var arena = new MemoryArena();
            _arenas[i] = arena;
            InitializeStore(_stores[i], arena);

            for (var j = 0; j < _fetches.Length; j++)
            {
                _results[i][j] = _fetches[j].Parse(arena);
            }

            if (merge)
            {
                Merge(i);
            }
        }
    }

    /// <summary>
    /// Merges the responses into every store and finalizes the result.
    /// </summary>
    public int MergeAndFinalize()
    {
        var errors = 0;

        for (var i = 0; i < _stores.Length; i++)
        {
            Merge(i);
            Finalize(_stores[i]);
            errors += _stores[i].Errors?.Count ?? 0;
        }

        return errors;
    }

    /// <summary>
    /// Finalizes the result of every store.
    /// </summary>
    public int Finalize()
    {
        var errors = 0;

        for (var i = 0; i < _stores.Length; i++)
        {
            Finalize(_stores[i]);
            errors += _stores[i].Errors?.Count ?? 0;
        }

        return errors;
    }

    /// <summary>
    /// Returns every store to its pooled state.
    /// </summary>
    public void Clean()
    {
        for (var i = 0; i < _stores.Length; i++)
        {
            _stores[i].Clean(MaxRetainedLength, MaxRetainedLength);
            _arenas[i]?.Dispose();
            _arenas[i] = null;
        }
    }

    public void Dispose()
    {
        foreach (var store in _stores)
        {
            store.Dispose();
        }
    }

    /// <summary>
    /// Runs the case once and returns the result data and errors.
    /// </summary>
    public ScenarioOutcome Describe()
    {
        using var arena = new MemoryArena();
        using var store = new FetchResultStore();
        InitializeStore(store, arena);

        foreach (var fetch in _fetches)
        {
            if (!fetch.Merge(store, fetch.Parse(arena)))
            {
                throw new InvalidOperationException(
                    $"The fetch from {fetch.SchemaName} stopped the execution.");
            }
        }

        Finalize(store);

        using var buffer = new PooledArrayWriter();
        store.Result.Data.WriteTo(buffer);
        var data = Encoding.UTF8.GetString(buffer.WrittenSpan);
        var errors = store.Errors is { Count: > 0 } list
            ? string.Join(", ", list.Select(e => $"{e.Path?.Print()}: {e.Message}"))
            : string.Empty;

        return new ScenarioOutcome(data, store.Errors?.Count ?? 0, errors);
    }

    /// <summary>
    /// Writes the source operations, result and errors of every case.
    /// </summary>
    public static void Probe(int entityCount)
    {
        foreach (var @case in Enum.GetValues<FetchResultStoreCase>())
        {
            var definition = CaseDefinition.Get(@case, entityCount);
            var plan = PlanOperation(s_schema.Value, definition.Operation);

            Console.WriteLine($"## {@case}");

            foreach (var fetch in GetPlannedFetches(plan))
            {
                Console.WriteLine($"{fetch.SchemaName}: {fetch.Text}");
            }

            try
            {
                using var scenario = Create(@case, entityCount, storeCount: 1);
                var outcome = scenario.Describe();
                Console.WriteLine($"data: {outcome.Data}");
                Console.WriteLine($"errors ({outcome.ErrorCount}): {outcome.Errors}");
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine($"FAILED: {ex.Message}");
            }

            Console.WriteLine();
        }
    }

    private void Merge(int storeIndex)
    {
        var store = _stores[storeIndex];
        var results = _results[storeIndex];

        for (var i = 0; i < _fetches.Length; i++)
        {
            _fetches[i].Merge(store, results[i]);
        }
    }

    private void InitializeStore(FetchResultStore store, MemoryArena arena)
        => store.Initialize(
            arena,
            _schema,
            DefaultErrorHandler.Default,
            _operation,
            _mode,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

    private static void Finalize(FetchResultStore store)
        => store.FinalizeResult(PolicyEvaluationResult.Empty);

    private static Fetch[] CreateFetches(
        FusionSchemaDefinition schema,
        OperationPlan plan,
        CaseDefinition definition)
    {
        var planned = GetPlannedFetches(plan);

        if (planned.Length != definition.Fetches.Length)
        {
            throw new InvalidOperationException(
                $"Expected {definition.Fetches.Length} fetches but the plan has {planned.Length}.");
        }

        var fetches = new Fetch[definition.Fetches.Length];
        using var arena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            arena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            definition.Mode,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        for (var i = 0; i < fetches.Length; i++)
        {
            var fetchDefinition = definition.Fetches[i];
            var fetch = CreateFetch(
                store,
                planned.Single(
                    p => p.SchemaName == fetchDefinition.SchemaName
                        && p.IsLookup == fetchDefinition.IsLookup
                        && p.Text.Contains(fetchDefinition.Selects, StringComparison.Ordinal)),
                fetchDefinition);
            fetch.Merge(store, fetch.Parse(arena));
            fetches[i] = fetch;
        }

        return fetches;
    }

    private static Fetch CreateFetch(
        FetchResultStore store,
        PlannedFetch planned,
        FetchDefinition definition)
    {
        CompactPath[] paths = [CompactPath.Root];
        CompactPath[][] additionalPaths = [[]];

        if (planned.IsLookup)
        {
            var variables = store.CreateVariableValueSets(
                planned.Targets,
                [],
                planned.Requirements);
            paths = new CompactPath[variables.Length];
            additionalPaths = new CompactPath[variables.Length][];

            for (var i = 0; i < variables.Length; i++)
            {
                paths[i] = variables[i].Path.Detach();
                additionalPaths[i] = new CompactPath[variables[i].AdditionalPaths.Length];
                var j = 0;

                foreach (var additionalPath in variables[i].AdditionalPaths)
                {
                    additionalPaths[i][j++] = additionalPath.Detach();
                }
            }
        }

        var payloads = new byte[paths.Length][];

        for (var i = 0; i < paths.Length; i++)
        {
            payloads[i] = Encoding.UTF8.GetBytes(definition.Payload(i));
        }

        var transportError = definition.IsTransportError
            ? ErrorBuilder.New().SetMessage("The source schema is unavailable.").Build()
            : null;

        return new Fetch(
            planned.SchemaName,
            planned.Source,
            planned.ResultSelectionSet,
            paths,
            additionalPaths,
            payloads,
            transportError);
    }

    private static PlannedFetch[] GetPlannedFetches(OperationPlan plan)
    {
        var fetches = new List<PlannedFetch>();

        foreach (var node in plan.AllNodes)
        {
            switch (node)
            {
                case OperationExecutionNode operation:
                    fetches.Add(
                        new PlannedFetch(
                            operation.SchemaName!,
                            operation.Source,
                            [operation.Target],
                            operation.Requirements.ToArray(),
                            operation.ResultSelectionSet,
                            Encoding.UTF8.GetString(operation.Operation.Value.Span)));
                    break;

                case OperationBatchExecutionNode batch:
                    foreach (var operation in batch.Operations)
                    {
                        fetches.Add(
                            new PlannedFetch(
                                operation.SchemaName!,
                                operation.Source,
                                operation switch
                                {
                                    SingleOperationDefinition single => [single.Target],
                                    BatchOperationDefinition multiple => multiple.Targets.ToArray(),
                                    _ => throw new InvalidOperationException()
                                },
                                operation.Requirements.ToArray(),
                                operation.ResultSelectionSet,
                                Encoding.UTF8.GetString(operation.SourceText.Value.Span)));
                    }

                    break;

                default:
                    throw new InvalidOperationException(
                        $"The plan contains an unsupported {node.Type} node.");
            }
        }

        return [.. fetches];
    }

    internal static OperationPlan PlanOperation(FusionSchemaDefinition schema, string operation)
    {
        const string id = "123456789101112";
        var rewriter = new DocumentRewriter(schema);
        var definition = rewriter
            .RewriteDocument(Utf8GraphQLParser.Parse(operation))
            .GetOperation(operationName: null);
        var pool = new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
            new DefaultPooledObjectPolicy<OrderedDictionary<string, List<FieldSelectionNode>>>());
        var compiler = new OperationCompiler(schema, pool);
        var planner = new OperationPlanner(
            schema,
            compiler,
            new PolicyResolver(new BuiltInPolicyProvider(), []));
        return planner.CreatePlan(id, id, id, definition);
    }

    private static FusionSchemaDefinition ComposeSchema()
    {
        List<SourceSchemaText> sourceSchemas =
        [
            new SourceSchemaText(
                "products",
                """
                type Query {
                  products: [Product]
                  productById(id: ID!): Product @lookup
                  catalog: Catalog @shareable
                  feed: [FeedItem!]!
                }

                type Product {
                  id: ID!
                  name: String!
                  sku: String!
                  price: Float!
                  tags: [String!]!
                  description: String
                  dimension: Dimension!
                  details: Details @shareable
                }

                type Dimension {
                  height: Int!
                  width: Int!
                  depth: Int!
                }

                type Details @shareable {
                  color: String
                  size: String
                  material: String!
                }

                type Catalog @shareable {
                  title: String!
                  entries: [Entry!]!
                }

                type Entry @shareable {
                  key: String!
                  label: String
                }

                union FeedItem = Product | Article | Video

                type Article {
                  id: ID!
                  title: String!
                  body: String!
                }

                type Video {
                  id: ID!
                  title: String!
                  duration: Int!
                }
                """),
            new SourceSchemaText(
                "reviews",
                """
                type Query {
                  productById(id: ID!): Product @lookup @internal
                  catalog: Catalog @shareable
                }

                type Product {
                  id: ID!
                  rating: Int
                  reviewCount: Int!
                  reviews: [Review!]!
                  details: Details @shareable
                }

                type Review {
                  id: ID!
                  stars: Int!
                  body: String
                }

                type Details @shareable {
                  weight: Int
                  origin: String
                }

                type Catalog @shareable {
                  version: Int!
                  entries: [Entry!]!
                }

                type Entry @shareable {
                  key: String!
                  count: Int
                }
                """)
        ];

        var composer = new SchemaComposer(
            sourceSchemas,
            new SchemaComposerOptions(),
            new CompositionLog());
        var result = composer.Compose();

        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Errors[0].Message);
        }

        return FusionSchemaDefinition.Create(result.Value.ToSyntaxNode());
    }

    private sealed class Fetch(
        string schemaName,
        SelectionPath source,
        ResultSelectionSet resultSelectionSet,
        CompactPath[] paths,
        CompactPath[][] additionalPaths,
        byte[][] payloads,
        IError? transportError)
    {
        private readonly CompactPath[] _failedPaths =
            [.. paths, .. additionalPaths.SelectMany(p => p)];
        private bool? _containsErrors;

        public string SchemaName => schemaName;

        public SourceSchemaResult[] Parse(MemoryArena arena)
        {
            if (transportError is not null)
            {
                return [];
            }

            var results = new SourceSchemaResult[payloads.Length];
            var containsErrors = false;

            for (var i = 0; i < payloads.Length; i++)
            {
                var payload = payloads[i];
                var document = SourceResultDocument.Parse(arena, payload, payload.Length);
                results[i] = new SourceSchemaResult(
                    paths[i],
                    document,
                    additionalPaths: new CompactPathSegment(
                        additionalPaths[i],
                        0,
                        additionalPaths[i].Length));
                containsErrors |= results[i].HasErrors;
            }

            _containsErrors = containsErrors;
            return results;
        }

        public bool Merge(FetchResultStore store, SourceSchemaResult[] results)
        {
            if (transportError is not null)
            {
                return store.AddErrors(transportError, resultSelectionSet, _failedPaths);
            }

            var containsErrors = _containsErrors!.Value;

            return results.Length == 1
                ? store.AddPartialResult(source, results[0], resultSelectionSet, containsErrors)
                : store.AddPartialResults(source, results, resultSelectionSet, containsErrors);
        }
    }

    private sealed record PlannedFetch(
        string SchemaName,
        SelectionPath Source,
        SelectionPath[] Targets,
        OperationRequirement[] Requirements,
        ResultSelectionSet ResultSelectionSet,
        string Text)
    {
        public bool IsLookup => Requirements.Length > 0;
    }

    private sealed record FetchDefinition(
        string SchemaName,
        bool IsLookup,
        string Selects,
        Func<int, string> Payload,
        bool IsTransportError = false);

    private sealed record CaseDefinition(
        string Operation,
        ErrorHandlingMode Mode,
        FetchDefinition[] Fetches)
    {
        private const string Products = "products";
        private const string Reviews = "reviews";

        private const string ProductQuery =
            "{ products { id name price rating reviewCount reviews { id stars body } } }";
        private const string LookupNullQuery =
            "{ products { id name details { color weight } rating reviewCount } }";
        private const string DuplicatesQuery = "{ products { id name rating reviewCount } }";
        private const string CountsEntity = """{"rating":#,"reviewCount":3}""";
        private const string CatalogQuery =
            "{ catalog { title version entries { key label count } } }";

        private const string ProductItem = """{"id":"p#","name":"Product #","price":#.5}""";
        private const string FullProductItem =
            """
            {"id":"p#","name":"Product #","sku":"sku-#","price":#.5,"tags":["a","b","c"],
            "description":"Description #","dimension":{"height":#,"width":2,"depth":3}}
            """;
        private const string ReviewsEntity =
            """
            {"rating":4,"reviewCount":3,"reviews":[{"id":"r#-0","stars":5,"body":"Great"},
            {"id":"r#-1","stars":4,"body":null},{"id":"r#-2","stars":3,"body":"Fine"}]}
            """;
        private const string NullEntity = """{"data":{"productById":null}}""";
        private const string WeightEntity = """{"data":{"productById":{"details":{"weight":#}}}}""";
        private static readonly string s_failedEntity = NullEntityWithError("\"productById\"");
        private const string CatalogVersion = """{"data":{"catalog":{"version":1}}}""";

        public static CaseDefinition Get(FetchResultStoreCase @case, int n)
            => @case switch
            {
                FetchResultStoreCase.FlatRoot => new(
                    "{ products { id name sku price tags description "
                    + "dimension { height width depth } } }",
                    ErrorHandlingMode.Propagate,
                    [Root(Products, Data(List("products", n, Item(FullProductItem))))]),

                FetchResultStoreCase.Leaves or FetchResultStoreCase.NullLeaves => new(
                    "{ products { a:description b:description c:description d:description "
                    + "e:description f:description g:description h:description } }",
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, Data(List("products", n, Item(
                            @case is FetchResultStoreCase.Leaves
                                ? """{"a":"x","b":"x","c":"x","d":"x","e":"x","f":"x","g":"x","h":"x"}"""
                                : """{"a":null,"b":null,"c":null,"d":null,"e":null,"f":null,"g":null,"h":null}"""))))
                    ]),

                FetchResultStoreCase.SharedOptionalNull or FetchResultStoreCase.SharedRequiredNull => new(
                    @case is FetchResultStoreCase.SharedOptionalNull
                        ? "{ products { id details { color weight } } }"
                        : "{ products { id details { material weight } } }",
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, Data(List("products", n, Item("""{"id":"p#","details":null}""")))),
                        Lookup(Reviews, Entity("""{"details":null}"""))
                    ]),

                FetchResultStoreCase.LookupBatch => new(
                    ProductQuery,
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, Data(List("products", n, Item(ProductItem)))),
                        Lookup(Reviews, Entity(ReviewsEntity))
                    ]),

                FetchResultStoreCase.LookupDuplicates => new(
                    DuplicatesQuery,
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, Data(List("products", n, DuplicateProduct))),
                        Lookup(Reviews, Entity(CountsEntity))
                    ]),

                FetchResultStoreCase.SharedObjectLookup => new(
                    "{ products { id name details { color size weight origin } } }",
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, Data(List("products", n, Item(
                            """
                            {"id":"p#","name":"Product #",
                            "details":{"color":"red","size":"L"}}
                            """)))),
                        Lookup(Reviews, Entity("""{"details":{"weight":#,"origin":"DE"}}"""))
                    ]),

                FetchResultStoreCase.SharedList_AB => new(
                    CatalogQuery,
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, "title", CatalogFromProducts(n)),
                        Root(Reviews, "version", CatalogVersion),
                        Root(Reviews, "count", CatalogCounts(n))
                    ]),

                FetchResultStoreCase.SharedList_BA => new(
                    CatalogQuery,
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Reviews, "version", CatalogVersion),
                        Root(Reviews, "count", CatalogCounts(n)),
                        Root(Products, "title", CatalogFromProducts(n))
                    ]),

                FetchResultStoreCase.AbstractList => new(
                    """
                    {
                      feed {
                        __typename
                        ... on Product { id name rating }
                        ... on Article { id title body }
                        ... on Video { id title duration }
                      }
                    }
                    """,
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, Data(List("feed", n, FeedItem))),
                        Lookup(Reviews, Entity("""{"rating":#}"""))
                    ]),

                FetchResultStoreCase.LegitNulls => new(
                    "{ products { id description details { color size weight } rating } }",
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, Data(List("products", n, Alternate(
                            """
                            {"id":"p#","description":null,
                            "details":{"color":null,"size":null}}
                            """,
                            """{"id":"p#","description":null,"details":null}""")))),
                        Lookup(Reviews, "rating", Entity("""{"rating":null}""")),
                        Lookup(Reviews, "weight", Alternate(
                            """{"data":{"productById":{"details":{"weight":null}}}}""",
                            """{"data":{"productById":{"details":null}}}"""))
                    ]),

                FetchResultStoreCase.AfterPendingSharedNull => new(
                    "{ catalog { title version } products { id name rating reviewCount } }",
                    ErrorHandlingMode.Propagate,
                    [
                        Root(
                            Products,
                            Data("\"catalog\":null," + List("products", n, DuplicateProduct))),
                        Lookup(Reviews, Entity(CountsEntity)),
                        Root(Reviews, "version", Data("\"catalog\":null"))
                    ]),

                FetchResultStoreCase.SharedNullFilled => new(
                    "{ products { id name details { color size weight origin } } }",
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, Data(List("products", n, Item(
                            """{"id":"p#","name":"Product #","details":null}""")))),
                        Lookup(Reviews, Entity("""{"details":{"weight":#,"origin":"DE"}}"""))
                    ]),

                FetchResultStoreCase.SharedNullWithErrors => new(
                    "{ products { id name details { color material weight } } }",
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, WithErrors(
                            Data(List("products", n, Item(
                                """{"id":"p#","name":"Product #","details":null}"""))),
                            n,
                            Item(Error(
                                "material failed",
                                "\"products\",#,\"details\",\"material\"")))),
                        Lookup(Reviews, Entity("""{"details":{"weight":#}}"""))
                    ]),

                FetchResultStoreCase.LookupReturnsNull
                    => LookupNull(n, ErrorHandlingMode.Propagate, NullEntity, NullEntity),
                FetchResultStoreCase.LookupReturnsNull_NullMode
                    => LookupNull(n, ErrorHandlingMode.Null, NullEntity, NullEntity),
                FetchResultStoreCase.FailedLookup
                    => LookupNull(n, ErrorHandlingMode.Propagate, s_failedEntity, s_failedEntity),
                FetchResultStoreCase.FailedLookup_NullMode
                    => LookupNull(n, ErrorHandlingMode.Null, s_failedEntity, s_failedEntity),
                FetchResultStoreCase.ExplainedNull
                    => LookupNull(
                        n,
                        ErrorHandlingMode.Propagate,
                        WeightEntity,
                        NullEntityWithError("\"productById\",\"reviewCount\"")),
                FetchResultStoreCase.UnexplainedNull
                    => LookupNull(
                        n,
                        ErrorHandlingMode.Propagate,
                        WeightEntity,
                        NullEntityWithError("\"productById\",\"rating\"")),

                FetchResultStoreCase.ManyListErrors => new(
                    "{ products { id name description } }",
                    ErrorHandlingMode.Propagate,
                    [
                        Root(Products, WithErrors(
                            Data(List("products", n, Alternate(
                                """{"id":"p#","name":"Product #","description":null}""",
                                "null"))),
                            n,
                            Alternate(
                                Error("description failed", "\"products\",#,\"description\""),
                                Error("name failed", "\"products\",#,\"name\""))))
                    ]),

                FetchResultStoreCase.WholeFetchFailure
                    => WholeFetchFailure(n, ErrorHandlingMode.Propagate),
                FetchResultStoreCase.WholeFetchFailure_NullMode
                    => WholeFetchFailure(n, ErrorHandlingMode.Null),

                _ => throw new ArgumentOutOfRangeException(nameof(@case))
            };

        private static CaseDefinition LookupNull(
            int n,
            ErrorHandlingMode mode,
            string details,
            string counts)
            => new(
                LookupNullQuery,
                mode,
                [
                    Root(Products, "products", Data(List("products", n, Item(
                        """{"id":"p#","name":"Product #","details":{"color":"red"}}""")))),
                    Lookup(Reviews, "weight", Item(details)),
                    Lookup(Reviews, "reviewCount", Item(counts))
                ]);

        private static CaseDefinition WholeFetchFailure(int n, ErrorHandlingMode mode)
            => new(
                ProductQuery,
                mode,
                [
                    Root(Products, Data(List("products", n, Item(ProductItem)))),
                    new FetchDefinition(
                        Reviews,
                        IsLookup: true,
                        Selects: string.Empty,
                        Entity(ReviewsEntity),
                        IsTransportError: true)
                ]);

        private static FetchDefinition Root(string schemaName, string payload)
            => Root(schemaName, string.Empty, payload);

        private static FetchDefinition Root(string schemaName, string selects, string payload)
            => new(schemaName, IsLookup: false, selects, _ => payload);

        private static FetchDefinition Lookup(string schemaName, Func<int, string> payload)
            => Lookup(schemaName, string.Empty, payload);

        private static FetchDefinition Lookup(
            string schemaName,
            string selects,
            Func<int, string> payload)
            => new(schemaName, IsLookup: true, selects, payload);

        private static Func<int, string> Item(string template)
        {
            var json = template.ReplaceLineEndings(string.Empty);
            return i => json.Replace("#", i.ToString(CultureInfo.InvariantCulture));
        }

        private static Func<int, string> Alternate(string even, string odd)
        {
            var evenItem = Item(even);
            var oddItem = Item(odd);
            return i => i % 2 == 0 ? evenItem(i) : oddItem(i);
        }

        private static Func<int, string> Entity(string value)
            => Item("{\"data\":{\"productById\":" + value.ReplaceLineEndings(string.Empty) + "}}");

        private static string NullEntityWithError(string path)
            => "{\"data\":{\"productById\":null},\"errors\":["
                + Error("lookup failed", path)
                + "]}";

        private static string Error(string message, string path)
            => "{\"message\":\"" + message + "\",\"path\":[" + path + "]}";

        private static string Data(string fields) => "{\"data\":{" + fields + "}}";

        private static string DuplicateProduct(int i)
            => "{\"id\":\"p" + (i / 2).ToString(CultureInfo.InvariantCulture)
                + "\",\"name\":\"Product " + i.ToString(CultureInfo.InvariantCulture) + "\"}";

        private static string FeedItem(int i)
            => (i % 3) switch
            {
                0 => Item("""{"__typename":"Product","id":"p#","name":"Product #"}""")(i),
                1 => Item(
                    """{"__typename":"Article","id":"a#","title":"Article #","body":"Body"}""")(i),
                _ => Item("""{"__typename":"Video","id":"v#","title":"Video #","duration":#}""")(i)
            };

        private static string CatalogFromProducts(int n)
            => Data(
                "\"catalog\":{\"title\":\"Catalog\","
                + List("entries", n, Item("""{"key":"k#","label":"Entry #"}"""))
                + "}");

        private static string CatalogCounts(int n)
            => Data("\"catalog\":{" + List("entries", n, Item("""{"count":#}""")) + "}");

        private static string List(string field, int n, Func<int, string> item)
        {
            var builder = new StringBuilder();
            builder.Append('"').Append(field).Append("\":[");

            for (var i = 0; i < n; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append(item(i));
            }

            return builder.Append(']').ToString();
        }

        private static string WithErrors(string payload, int n, Func<int, string> error)
        {
            var builder = new StringBuilder(payload, 0, payload.Length - 1, payload.Length * 2);
            builder.Append(",\"errors\":[");

            for (var i = 0; i < n; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append(error(i));
            }

            return builder.Append("]}").ToString();
        }
    }
}

/// <summary>
/// The result data and errors of a case.
/// </summary>
internal readonly record struct ScenarioOutcome(string Data, int ErrorCount, string Errors);
