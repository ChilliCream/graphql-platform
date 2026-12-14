using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Caching.Memory;
using HotChocolate.Execution;
using HotChocolate.Fusion.Configuration;
using HotChocolate.Fusion.Execution.ApolloFederation;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Planning;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;
using FusionNameNode = HotChocolate.Fusion.Language.NameNode;
using ObjectFieldNode = HotChocolate.Language.ObjectFieldNode;
using StringValueNode = HotChocolate.Language.StringValueNode;

namespace HotChocolate.Fusion.Execution;

public sealed class DeferredRequirementImportTests : PolicyExecutionTestBase
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Execute_Should_ImportIndependentTuples_When_OneLookupCanSkip(bool parsed, bool present)
    {
        // arrange
        var client = new LookupClient(present);
        var schema = CreateSchema();
        var capture = new PlanCapture();
        var cancellationToken = TestContext.Current.CancellationToken;
        var executor = await CreateExecutorAsync(schema, client, capture, cancellationToken);
        var request = CreateRequest("{ user { id ... @defer { changed: summary good: healthy } } }").Build();

        // act
        var payloads = await ExecuteWithPlanAsync(schema, client, capture, executor, request, parsed, cancellationToken);
        AssertGraph(client.ParsedPlan ?? capture.Plan!);
        // assert
        Assert.Equal((1, 1, present ? 1 : 0, true),
            (client.RootCalls, client.HealthyCalls, client.AffectedCalls, client.PlanMatches));
        var healthyKey = GetConsumerRequirements(client.ParsedPlan ?? capture.Plan!, "healthy")[0].Key;
        Assert.Equal([new KeyValuePair<string, string?>(healthyKey, "7")], client.HealthyInputs);
        AssertAffectedInputs(client, client.ParsedPlan ?? capture.Plan!, present);
        payloads.MatchInlineSnapshots([
            """
            {"data":{"user":{"id":"7"}},"pending":[{"id":"0","path":["user"]}],"hasNext":true}
            """,
            present
                ? """
                    {"incremental":[{"id":"0","data":{"changed":"90210","good":"ok"}}],"completed":[{"id":"0"}],"hasNext":false}
                    """
                : """
                    {"incremental":[{"id":"0","data":{"changed":null,"good":"ok"}}],"completed":[{"id":"0"}],"hasNext":false}
                    """]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Execute_Should_PrepareAllListTargets_When_OneTupleMissesLaterIndices(bool parsed, bool reverse)
    {
        // arrange
        var affectedSchema = reverse ? "z_affected" : "affected";
        var client = new LookupClient(present: true) { AffectedSchema = affectedSchema };
        var schema = CreateSchema(list: true, affectedSchema);
        var capture = new PlanCapture();
        var cancellationToken = TestContext.Current.CancellationToken;
        var executor = await CreateExecutorAsync(schema, client, capture, cancellationToken);
        var fields = reverse ? "good: healthy(label: $label) changed: summary" : "changed: summary good: healthy(label: $label)";
        var request = CreateRequest($$"""
            query ($label: String = "forwarded") { users { id ... @defer { {{fields}} } } }
            """).Build();

        // act
        var payloads = await ExecuteWithPlanAsync(schema, client, capture, executor, request, parsed, cancellationToken);
        var plan = client.ParsedPlan ?? capture.Plan!;
        TestContext.Current.TestOutputHelper!.WriteLine(new JsonOperationPlanFormatter().Format(plan));

        // assert
        Assert.Equal((1, 1, 1, true), (client.RootCalls, client.HealthyCalls, client.AffectedCalls, client.PlanMatches));
        var healthyKey = GetConsumerRequirements(plan, "healthy")[0].Key;
        Assert.Equal([new("label", "forwarded"), new(healthyKey, "7"), new("label", "forwarded"), new(healthyKey, "9")],
            client.HealthyInputs);
        Assert.Equal([1, 0], client.HealthyAdditionalPathCounts);
        Assert.Equal(reverse ? ["healthy", affectedSchema] : [affectedSchema, "healthy"],
            plan.IncrementalPlans.Single().AllNodes.Cast<OperationExecutionNode>().Select(node => node.SchemaName));
        AssertAffectedInputs(client, plan, present: true);
        payloads.MatchInlineSnapshots([
            """
            {"data":{"users":[{"id":"7"},{"id":"7"},{"id":"9"}]},"pending":[{"id":"0","path":["users"]}],"hasNext":true}
            """,
            reverse
                ? """
                    {"incremental":[{"id":"0","subPath":[0],"data":{"good":"ok","changed":"90210"}},{"id":"0","subPath":[1],"data":{"good":"ok","changed":null}},{"id":"0","subPath":[2],"data":{"good":"ok","changed":null}}],"completed":[{"id":"0"}],"hasNext":false}
                    """
                : """
                    {"incremental":[{"id":"0","subPath":[0],"data":{"changed":"90210","good":"ok"}},{"id":"0","subPath":[1],"data":{"changed":null,"good":"ok"}},{"id":"0","subPath":[2],"data":{"changed":null,"good":"ok"}}],"completed":[{"id":"0"}],"hasNext":false}
                    """]);
    }

    [Fact]
    public async Task CreateVariableValueSets_Should_SelectExactGroup_And_ClearItOnPoolReturn()
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var snapshots = new List<string>();
        var client = new LookupClient(present: true)
        {
            InspectRoot = async root =>
            {
                var pool = root.Schema.Services.GetRequiredService<OperationPlanContextPool>();
                var parent = root.GetResultStoreForChildDefer();
                var path = SelectionPath.Root.AppendField("user");
                var id = Requirement("id", path);
                var zip = Requirement("zip", path);
                var healthy = parent.CreateVariableValueSets(CompactPath.Root, [new ObjectFieldNode("id", new StringValueNode("imported"))]);
                var complete = parent.CreateVariableValueSets(CompactPath.Root,
                    [new ObjectFieldNode("id", new StringValueNode("reused")), new ObjectFieldNode("zip", new StringValueNode("90210"))]);
                using var arena = new MemoryArena();
                using var cts = new CancellationTokenSource();

                var child = pool.Rent();
                await using (child)
                {
                    Initialize(child);
                    child.SetRequirements([([], Keys("id", "zip")), ([healthy], Keys("id"))]);
                    var node = (OperationExecutionNode)((OperationPlan)root.OperationPlan).RootNodes.Single();
                    var source = """{"data":{"user":{"id":"local","zip":"10001"}}}"""u8.ToArray();
                    child.GetResultStoreForChildDefer().AddPartialResult(SelectionPath.Root,
                        new SourceSchemaResult(CompactPath.Root, SourceResultDocument.Parse(arena, source, source.Length)),
                        node.ResultSelectionSet, containsErrors: false);
                    AssertImportedRouting(child, path, id, zip, snapshots);
                }

                var reused = pool.Rent();
                await using (reused)
                {
                    Assert.Same(child, reused);
                    Initialize(reused);
                    reused.SetRequirements([complete], Keys("id", "zip"));
                    var projected = reused.CreateVariableValueSets(path, [], [id]);
                    snapshots.Add(Normalize(projected.Single().Values));
                }

                void Initialize(OperationPlanContext context)
                    => context.Initialize(root.RequestContext, root.Variables, -1, PolicyEvaluationResult.Empty,
                        root.OperationPlan, cts, arena);
            }
        };
        var executor = await CreateExecutorAsync(CreateSchema(list: true), client, new PlanCapture(), cancellationToken);
        var request = CreateRequest("""query ($label: String = "forwarded") { user(label: $label) { id zip } }""").Build();

        // act
        await ExecuteAsync(executor, request, cancellationToken);

        // assert
        snapshots.MatchInlineSnapshots([
            """{"id":"local","zip":"10001"}""",
            """{"id":"imported"}""",
            """{"representations":[{"__typename":"User","id":"imported"}],"label":"forwarded"}""",
            """{"id":"reused"}"""]);
    }

    private static void AssertImportedRouting(
        OperationPlanContext context, SelectionPath path, OperationRequirement id, OperationRequirement zip, List<string> snapshots)
    {
        var local = context.GetResultStoreForChildDefer().CreateVariableValueSets(path, [], [id, zip]);
        snapshots.Add(Normalize(local.Single().Values));
        var exact = context.CreateVariableValueSets(path, [], [id]);
        snapshots.Add(Normalize(exact.Single().Values));
        Assert.True(exact == context.CreateVariableValueSets([path], [], [id]));
        Assert.Empty(context.CreateVariableValueSets(path, ["label"], [zip, id]));
        var candidates = new EntityReuseCandidateList([path], ["id", "zip"], ["id"], []);
        var failed = context.CreateVariableValueSets([path], [], [id, zip], candidates, out var reused);
        Assert.Empty(failed);
        Assert.Equal(0, reused);
        AssertRepresentationRouting(context, path, id, zip, candidates, snapshots);
    }

    private static void AssertRepresentationRouting(
        OperationPlanContext context,
        SelectionPath path,
        OperationRequirement id,
        OperationRequirement zip,
        EntityReuseCandidateList candidates,
        List<string> snapshots)
    {
        var idShape = new RepresentationShapeNode("id", "id", default, [], 0, [], false, false, null, null, null, false);
        var zipShape = new RepresentationShapeNode("zip", "zip", default, [], 1, [], false, false, null, null, null, false);
        var forwarded = context.CreateRepresentationVariableValue(path, ["label"], [id], [idShape], "User", "representations");
        snapshots.Add(Normalize(forwarded.Value));
        Assert.True(context.CreateRepresentationVariableValue(path, [], [id, zip], [idShape, zipShape], "User", "representations").IsEmpty);
        Assert.True(context.CreateRepresentationVariableValue([path], [], [id, zip], [idShape, zipShape], "User", "representations",
            candidates, out var reused).IsEmpty);
        Assert.Equal(0, reused);
        Assert.Empty(context.CreateRepresentationVariableValues([path], ["label"], [id, zip], [idShape, zipShape], "User", "representations"));
    }

    private static HashSet<string> Keys(params string[] keys) => new(keys, StringComparer.Ordinal);

    private static OperationRequirement Requirement(string key, SelectionPath path)
        => new(key, new NonNullTypeNode(new NamedTypeNode("String")), path,
            new PathNode(new PathSegmentNode(new FusionNameNode(key))), []);

    private static string Normalize(JsonSegment json) => Encoding.UTF8.GetString(json.AsSequence().ToArray());

    private static DocumentNode CreateSchema(bool list = false, string affectedSchema = "affected")
        => ComposeSchemaDocument(defaultListSize: list ? 3 : 2,
            $$"""
            # name: healthy
            type Query { healthyById(id: ID!): User @lookup @internal }
            type User @key(fields: "id") { id: ID! healthy{{(list ? "(label: String)" : "")}}: String }
            """,
            $$"""
            # name: root
            type Query { user{{(list ? "(label: String)" : "")}}: User {{(list ? "users: [User!]!" : "")}} }
            type User @key(fields: "id") @key(fields: "accountId zip") { id: ID! accountId: ID! zip: String }
            """,
            $$"""
            # name: {{affectedSchema}}
            type Query { affectedById(id: ID! @is(field: "accountId"), zip: String!): User @lookup @internal }
            type User @key(fields: "accountId zip") { accountId: ID! zip: String summary: String }
            """);

    private static async Task<List<string>> ExecuteWithPlanAsync(
        DocumentNode schema,
        LookupClient client,
        PlanCapture capture,
        IRequestExecutor executor,
        IOperationRequest request,
        bool parsed,
        CancellationToken cancellationToken)
    {
        if (parsed)
        {
            await ExecuteAsync(executor, request, cancellationToken);
            var json = new JsonOperationPlanFormatter().Format(capture.Plan!);
            client.Clear();
            executor = await CreateExecutorAsync(schema, client, new PlanCapture(), cancellationToken);
            var services = executor.Schema.Services;
            var parser = new JsonOperationPlanParser(
                services.GetRequiredService<OperationCompiler>(), services.GetRequiredService<IPolicyResolver>());
            client.ParsedPlan = parser.Parse(Encoding.UTF8.GetBytes(json));
            Assert.Equal(json, new JsonOperationPlanFormatter().Format(client.ParsedPlan));
            services.GetRequiredService<Cache<OperationPlan>>().TryAdd(capture.OperationId!, client.ParsedPlan);
        }

        var payloads = await ExecuteAsync(executor, request, cancellationToken);
        var output = TestContext.Current.TestOutputHelper!;
        output.WriteLine($"Calls (root/healthy/affected): {client.RootCalls}/{client.HealthyCalls}/{client.AffectedCalls}");
        foreach (var payload in payloads)
        {
            output.WriteLine(payload);
        }

        return payloads.Select(payload => JsonSerializer.Serialize(JsonElement.Parse(payload))).ToList();
    }

    private static void AssertAffectedInputs(LookupClient client, OperationPlan plan, bool present)
    {
        var requirements = GetConsumerRequirements(plan, client.AffectedSchema);
        Assert.Equal(present
            ? [new(requirements[0].Key, "17"), new(requirements[1].Key, "90210")]
            : [], client.AffectedInputs);
    }

    private static ImmutableArray<OperationRequirement> GetConsumerRequirements(OperationPlan plan, string schema)
        => plan.IncrementalPlans.Single().AllNodes.OfType<OperationExecutionNode>()
            .Single(node => node.SchemaName == schema).GetRequirementsArray();

    private static void AssertGraph(OperationPlan plan)
    {
        TestContext.Current.TestOutputHelper!.WriteLine(new JsonOperationPlanFormatter().Format(plan));
        var parent = (OperationExecutionNode)plan.RootNodes.Single();
        var child = plan.IncrementalPlans.Single();
        var consumers = child.AllNodes.Cast<OperationExecutionNode>().OrderBy(node => node.SchemaName).ToArray();
        Assert.Equal("root", parent.SchemaName);
        Assert.Equal(["affected", "healthy"], consumers.Select(node => node.SchemaName));
        Assert.Equal([(0, 0, 1, parent.Id), (0, 0, 1, parent.Id)], consumers.Select(node =>
            (node.Dependencies.Length, node.OptionalDependencies.Length, node.ParentDependencies.Length, node.ParentDependencies[0])));
        Assert.Equal([("accountId", "ID!"), ("zip", "String!"), ("id", "ID!")],
            consumers.SelectMany(node => node.GetRequirementsArray()).Select(req => (req.Map.ToString(), req.Type.ToString())));
        Assert.Equal(["$.user"], consumers.SelectMany(node => node.GetRequirementsArray())
            .Select(req => req.Path.ToString()).Distinct());
    }

    private static async Task<List<string>> ExecuteAsync(
        IRequestExecutor executor, IOperationRequest request, CancellationToken cancellationToken)
    {
        await using var result = await executor.ExecuteAsync(request, cancellationToken);
        return await ReadPayloadsAsync(result, cancellationToken);
    }

    private static async Task<IRequestExecutor> CreateExecutorAsync(
        DocumentNode schema, LookupClient client, PlanCapture capture, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        var builder = services.AddGraphQLGateway().AddInMemoryConfiguration(schema);
        builder.AddOperationPlannerInterceptor(_ => capture);
        services.AddSingleton<ISourceSchemaClientFactory>(new PolicyTestClientFactory(client));
        FusionSetupUtilities.Configure(builder, setup =>
        {
            setup.ClientConfigurationModifiers.Add(_ => new PolicyTestClientConfiguration("root"));
            setup.ClientConfigurationModifiers.Add(_ => new PolicyTestClientConfiguration("healthy"));
            setup.ClientConfigurationModifiers.Add(_ => new PolicyTestClientConfiguration(client.AffectedSchema));
        });
        return await services.BuildGatewayAsync(cancellationToken);
    }

    private sealed class PlanCapture : IOperationPlannerInterceptor
    {
        public OperationPlan? Plan { get; private set; }
        public string? OperationId { get; private set; }

        public void OnAfterPlanCompleted(OperationDocumentInfo operationDocumentInfo, OperationPlan operationPlan)
        {
            OperationId = operationDocumentInfo.OperationId;
            Plan = operationPlan;
        }
    }

    private sealed class LookupClient(bool present) : ISourceSchemaClient
    {
        public string AffectedSchema { get; init; } = "affected";
        public Func<OperationPlanContext, Task>? InspectRoot { get; init; }
        public OperationPlan? ParsedPlan { get; set; }
        public bool PlanMatches { get; private set; }
        public int RootCalls { get; private set; }
        public int HealthyCalls { get; private set; }
        public int AffectedCalls { get; private set; }
        public List<KeyValuePair<string, string?>> HealthyInputs { get; } = [];
        public List<KeyValuePair<string, string?>> AffectedInputs { get; } = [];
        public List<int> HealthyAdditionalPathCounts { get; } = [];
        public SourceSchemaClientCapabilities Capabilities => SourceSchemaClientCapabilities.None;

        public void Clear()
        {
            RootCalls = 0;
            HealthyCalls = 0;
            AffectedCalls = 0;
            HealthyInputs.Clear();
            AffectedInputs.Clear();
            HealthyAdditionalPathCounts.Clear();
        }

        public async IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            var operation = Utf8GraphQLParser.Parse(request.OperationSourceText.Value.Span)
                .Definitions.OfType<OperationDefinitionNode>().Single();
            var root = operation.SelectionSet.Selections.OfType<FieldNode>().Single();
            var rootName = root.Alias?.Value ?? root.Name.Value;
            if (root.Name.Value is "user" or "users")
            {
                RootCalls++;
                if (InspectRoot is not null)
                {
                    try
                    {
                        await InspectRoot(context);
                    }
                    catch (Exception exception)
                    {
                        TestContext.Current.TestOutputHelper!.WriteLine(exception.ToString());
                        throw;
                    }
                }

                PlanMatches = ParsedPlan is null || ReferenceEquals(context.OperationPlan, ParsedPlan);
                var first = new { id = "7", accountId = "17", zip = present ? "90210" : null };
                if (root.Name.Value == "users")
                {
                    yield return CreateResult(new[] { first, first with { zip = null }, first with { id = "9", zip = null } }, CompactPath.Root);
                }
                else
                {
                    yield return CreateResult(first, CompactPath.Root);
                }

                yield break;
            }

            var healthy = root.Name.Value == "healthyById";
            if (healthy)
            {
                HealthyCalls++;
            }
            else if (root.Name.Value == "affectedById")
            {
                AffectedCalls++;
            }
            else
            {
                throw new InvalidOperationException($"Unexpected source field: {root.Name.Value}");
            }

            var selection = root.SelectionSet!.Selections.OfType<FieldNode>().Single();
            foreach (var row in request.Variables)
            {
                if (healthy)
                {
                    HealthyAdditionalPathCounts.Add(row.AdditionalPaths.Length);
                }

                using var values = JsonDocument.Parse(row.Values.AsSequence());
                TestContext.Current.TestOutputHelper!.WriteLine($"{root.Name.Value} {values.RootElement}");
                (healthy ? HealthyInputs : AffectedInputs).AddRange(values.RootElement.EnumerateObject()
                    .Select(property => new KeyValuePair<string, string?>(property.Name, property.Value.GetString())));
                var value = healthy
                    ? "ok"
                    : values.RootElement.GetProperty(((VariableNode)root.Arguments.Single(arg => arg.Name.Value == "zip").Value)
                        .Name.Value).GetString();
                yield return CreateResult(new Dictionary<string, string?> { [selection.Alias?.Value ?? selection.Name.Value] = value }, row.Path, row.AdditionalPaths);
            }

            SourceSchemaResult CreateResult(object value, CompactPath path, CompactPathSegment additionalPaths = default)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new { data = new Dictionary<string, object> { [rootName] = value } });
                return new SourceSchemaResult(path,
                    SourceResultDocument.Parse(context.MemorySource.GetNextArena(), bytes, bytes.Length),
                    additionalPaths: additionalPaths);
            }
        }

        public IAsyncEnumerable<SourceSchemaBatchResult> ExecuteBatchAsync(
            OperationPlanContext context, ImmutableArray<SourceSchemaClientRequest> requests,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context, SourceSchemaClientRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
