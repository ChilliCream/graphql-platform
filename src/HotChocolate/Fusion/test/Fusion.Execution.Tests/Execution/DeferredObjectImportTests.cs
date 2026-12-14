using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using HotChocolate.Caching.Memory;
using HotChocolate.Execution;
using HotChocolate.Fusion.Configuration;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Planning;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Execution;

public sealed class DeferredObjectImportTests
    : PolicyExecutionTestBase, IOperationPlannerInterceptor, ISourceSchemaClient
{
    private OperationPlan _freshPlan = null!;
    private string _operationId = null!;
    private IOperationPlan? _observedPlan;
    private IOperationPlan? _observedLookupPlan;
    private int _rootCalls;
    private int _lookupCalls;
    private string? _id;
    private string? _currency;
    private bool _nullTarget;
    private bool _missingTarget;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Execute_Should_DeliverAmount_When_ImportingNestedObject(bool parsed)
    {
        // arrange
        const string query = "{ me { latestTransaction { id ... @defer { amount } } } }";

        // act
        var (plan, payloads) = await ExecuteAsync(query, parsed);

        // assert
        Assert.Same(plan, _observedPlan);
        Assert.Equal((1, 1, "7", null), (_rootCalls, _lookupCalls, _id, _currency));
        var child = plan.IncrementalPlans.Single().Operation;
        Assert.Equal(GetPathIds(plan.Operation, "me", "latestTransaction"),
            GetPathIds(child, "me", "latestTransaction"));
        Assert.Same(plan.IncrementalPlans.Single(), _observedLookupPlan);
        payloads.MatchInlineSnapshots([
            NormalizePayload("""
                {"data":{"me":{"latestTransaction":{"id":"7"}}},
                 "pending":[{"id":"0","path":["me","latestTransaction"]}],"hasNext":true}
                """),
            """{"incremental":[{"id":"0","data":{"amount":"CAD"}}],"completed":[{"id":"0"}],"hasNext":false}"""]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Execute_Should_DeliverAmount_When_ParentSelectionsDiffer(bool parsed)
    {
        // arrange
        const string query = """
            { viewer: me { billing { currency(region: "EU") { isoCode } } tx: latestTransaction {
                id ... @defer { price: amount }
            } } }
            """;

        // act
        var (plan, payloads) = await ExecuteAsync(query, parsed, scoped: true);

        // assert
        Assert.Same(plan, _observedPlan);
        Assert.Equal((1, 1, "7", "CAD"), (_rootCalls, _lookupCalls, _id, _currency));
        var child = plan.IncrementalPlans.Single().Operation;
        var parentIds = GetPathIds(plan.Operation, "viewer", "tx");
        var childIds = GetPathIds(child, "viewer", "tx");
        Assert.NotEqual(parentIds.Field, childIds.Field);
        Assert.Equal(GetPathIds(plan.Operation, "viewer", "billing"), childIds);
        Assert.Same(plan.IncrementalPlans.Single(), _observedLookupPlan);
        payloads.MatchInlineSnapshots([
            NormalizePayload("""
                {"data":{"viewer":{"billing":{"currency":{"isoCode":"EUR"}},"tx":{"id":"7"}}},
                 "pending":[{"id":"0","path":["viewer","tx"]}],"hasNext":true}
                """),
            """{"incremental":[{"id":"0","data":{"price":"CAD"}}],"completed":[{"id":"0"}],"hasNext":false}"""]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Execute_Should_DeliverAmount_When_ImportingShallowObject(bool parsed)
    {
        // arrange
        const string query = "{ latestTransaction { id ... @defer { amount } } }";

        // act
        var (plan, payloads) = await ExecuteAsync(query, parsed);

        // assert
        Assert.Same(plan, _observedPlan);
        Assert.Equal((1, 1, "7"), (_rootCalls, _lookupCalls, _id));
        payloads.MatchInlineSnapshots([
            NormalizePayload("""
                {"data":{"latestTransaction":{"id":"7"}},
                 "pending":[{"id":"0","path":["latestTransaction"]}],"hasNext":true}
                """),
            """{"incremental":[{"id":"0","data":{"amount":"CAD"}}],"completed":[{"id":"0"}],"hasNext":false}"""]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Execute_Should_DeliverAmount_When_NotDeferred(bool parsed)
    {
        // arrange
        const string query = "{ me { latestTransaction { id amount } } }";

        // act
        var (plan, payloads) = await ExecuteAsync(query, parsed);

        // assert
        Assert.Same(plan, _observedPlan);
        Assert.Equal((1, 1, "7"), (_rootCalls, _lookupCalls, _id));
        payloads.MatchInlineSnapshots(["""{"data":{"me":{"latestTransaction":{"id":"7","amount":"CAD"}}}}"""]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Execute_Should_NotDeliverPatch_When_TargetIsNullOrMissing(bool parsed, bool missing)
    {
        // arrange
        _nullTarget = true;
        _missingTarget = missing;
        const string query = "{ me { latestTransaction { id ... @defer { amount } } } }";

        // act
        var (plan, payloads) = await ExecuteAsync(query, parsed);

        // assert
        Assert.Same(plan, _observedPlan);
        Assert.Equal((1, 0), (_rootCalls, _lookupCalls));
        payloads.MatchInlineSnapshots([
            NormalizePayload("""
                {"data":{"me":{"latestTransaction":null}},
                 "pending":[{"id":"0","path":["me","latestTransaction"]}],"hasNext":true}
                """),
            """{"completed":[{"id":"0"}],"hasNext":false}"""]);
    }

    private async Task<(OperationPlan Plan, List<string> Payloads)> ExecuteAsync(
        string query,
        bool parsed,
        bool scoped = false)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var schema = scoped
            ? ComposeSchemaDocument(defaultListSize: 2,
                """
                # name: a
                type Query { me: User transactionById(id: ID!): Transaction @lookup @internal }
                type User @context(name: "userContext") { billing: Preferences! latestTransaction: Transaction }
                type Preferences { currency(region: String): Currency! }
                type Currency { isoCode: String }
                type Transaction @key(fields: "id") {
                  id: ID!
                  amount(currency: String @require(
                    field: "$userContext.billing.currency(region: \"CA\").isoCode"
                  )): String
                }
                """)
            : ComposeSchemaDocument(defaultListSize: 2,
                """
                # name: a
                type Query { me: User latestTransaction: Transaction }
                type User { latestTransaction: Transaction }
                type Transaction @key(fields: "id") { id: ID! }
                """,
                """
                # name: b
                type Query { transactionById(id: ID!): Transaction @lookup @internal }
                type Transaction @key(fields: "id") { id: ID! amount: String }
                """);
        var request = CreateRequest(query).Build();
        var executor = await CreateExecutorAsync(schema, cancellationToken);
        OperationPlan? parsedPlan = null;
        if (parsed)
        {
            await using (var warmup = await executor.ExecuteAsync(request, cancellationToken))
            {
                await ReadPayloadsAsync(warmup, cancellationToken);
            }

            var json = new JsonOperationPlanFormatter().Format(_freshPlan);
            executor = await CreateExecutorAsync(schema, cancellationToken);
            var services = executor.Schema.Services;
            var parser = new JsonOperationPlanParser(
                services.GetRequiredService<OperationCompiler>(), services.GetRequiredService<IPolicyResolver>());
            parsedPlan = parser.Parse(Encoding.UTF8.GetBytes(json));
            services.GetRequiredService<Cache<OperationPlan>>().TryAdd(_operationId, parsedPlan);
            _observedPlan = _observedLookupPlan = null;
            _rootCalls = _lookupCalls = 0;
            _id = _currency = null;
        }

        await using var result = await executor.ExecuteAsync(request, cancellationToken);
        var payloads = await ReadPayloadsAsync(result, cancellationToken);
        var plan = parsedPlan ?? _freshPlan;
        Log(new JsonOperationPlanFormatter().Format(plan));
        foreach (var payload in payloads)
        {
            Log(payload);
        }

        return (plan, payloads.Select(NormalizePayload).ToList());
    }

    private async Task<IRequestExecutor> CreateExecutorAsync(DocumentNode schema, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        var builder = services.AddGraphQLGateway().AddInMemoryConfiguration(schema);
        builder.AddOperationPlannerInterceptor(_ => this);
        services.AddSingleton<ISourceSchemaClientFactory>(new PolicyTestClientFactory(this));
        FusionSetupUtilities.Configure(builder, setup =>
        {
            setup.ClientConfigurationModifiers.Add(_ => new PolicyTestClientConfiguration("a"));
            setup.ClientConfigurationModifiers.Add(_ => new PolicyTestClientConfiguration("b"));
        });
        return await services.BuildGatewayAsync(cancellationToken);
    }

    private static (int Root, int Field) GetPathIds(Operation operation, string root, string field)
    {
        var selection = operation.RootSelectionSet.Selections.ToArray().Single(s => s.ResponseName == root);
        var nested = operation.GetSelectionSet(selection).Selections.ToArray().Single(s => s.ResponseName == field);
        Log($"{operation.Id}: {root}/{field} = [{selection.Id},{nested.Id}]");
        return (selection.Id, nested.Id);
    }

    private static string NormalizePayload(string payload) => JsonSerializer.Serialize(JsonElement.Parse(payload));

    private static string ResponseName(FieldNode field) => (field.Alias ?? field.Name).Value;

    private static void Log(string message) => TestContext.Current.TestOutputHelper!.WriteLine(message);

    void IOperationPlannerInterceptor.OnAfterPlanCompleted(OperationDocumentInfo info, OperationPlan plan)
    {
        _freshPlan = plan;
        _operationId = info.OperationId!;
    }

    SourceSchemaClientCapabilities ISourceSchemaClient.Capabilities => SourceSchemaClientCapabilities.None;

    async IAsyncEnumerable<SourceSchemaResult> ISourceSchemaClient.ExecuteAsync(
        OperationPlanContext context,
        SourceSchemaClientRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        var operation = (OperationDefinitionNode)Utf8GraphQLParser.Parse(request.OperationSourceText.Value.Span)
            .Definitions.Single();
        Log(operation.ToString(false));
        var root = operation.SelectionSet.Selections.OfType<FieldNode>().Single();
        if (root.Name.Value != "transactionById")
        {
            _rootCalls++;
            _observedPlan = context.OperationPlan;
            object? transaction = _nullTarget ? null : new { id = "7" };
            var rootValue = transaction;
            if (root.Name.Value == "me")
            {
                var fields = root.SelectionSet!.Selections.OfType<FieldNode>().ToArray();
                var target = fields.Single(field => field.Name.Value == "latestTransaction");
                var user = new Dictionary<string, object?>();
                if (!_missingTarget)
                {
                    user.Add(ResponseName(target), transaction);
                }

                var billing = fields.SingleOrDefault(field => field.Name.Value == "billing");
                if (billing is not null)
                {
                    user[ResponseName(billing)] = billing.SelectionSet!.Selections.OfType<FieldNode>().ToDictionary(
                        ResponseName,
                        field => new
                        {
                            isoCode = ((StringValueNode)field.Arguments.Single().Value).Value == "CA" ? "CAD" : "EUR"
                        });
                }

                rootValue = user;
            }

            yield return Reply(rootValue, CompactPath.Root);
            yield break;
        }

        _lookupCalls++;
        _observedLookupPlan = context.OperationPlan;
        var row = request.Variables.Single();
        using var variables = JsonDocument.Parse(row.Values.AsSequence());
        _id = ReadVariable(root.Arguments.Single());
        var amount = root.SelectionSet!.Selections.OfType<FieldNode>().Single();
        _currency = amount.Arguments.SingleOrDefault() is { } currency ? ReadVariable(currency) : null;
        var path = string.Join(',', row.Path.Segments.ToArray());
        Log($"Target [{path}], variables {variables.RootElement.GetRawText()}");
        if (context.OperationPlan is IncrementalPlan && !row.Path.IsRoot)
        {
            var data = context.GetResultStoreForChildDefer().Result.Data;
            var next = context.OperationPlan.Operation.RootSelectionSet.Selections[0];
            Log($"Child root field {next.ResponseName}: {data.GetPropertyBySelectionId(next.Id).ValueKind}");
        }

        yield return Reply(new Dictionary<string, string> { [ResponseName(amount)] = _currency ?? "CAD" }, row.Path);

        string? ReadVariable(ArgumentNode argument) => variables.RootElement
            .GetProperty(((VariableNode)argument.Value).Name.Value).GetString();

        SourceSchemaResult Reply(object? value, CompactPath path)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                data = new Dictionary<string, object?> { [ResponseName(root)] = value }
            });
            Log(Encoding.UTF8.GetString(bytes));
            return new SourceSchemaResult(
                path, SourceResultDocument.Parse(context.MemorySource.GetNextArena(), bytes, bytes.Length));
        }
    }

    IAsyncEnumerable<SourceSchemaBatchResult> ISourceSchemaClient.ExecuteBatchAsync(
        OperationPlanContext context,
        ImmutableArray<SourceSchemaClientRequest> requests,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    IAsyncEnumerable<SourceSchemaResult> ISourceSchemaClient.SubscribeAsync(
        OperationPlanContext context,
        SourceSchemaClientRequest request,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    ValueTask IAsyncDisposable.DisposeAsync() => ValueTask.CompletedTask;
}
