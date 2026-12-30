using System.Diagnostics;
using System.Text.Json;
using HotChocolate.Diagnostics;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Rewriters;
using HotChocolate.Fusion.Planning;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.PersistedOperations;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using static CookieCrumble.TestEnvironment;
using static HotChocolate.Fusion.Diagnostics.ActivityTestHelper;

namespace HotChocolate.Fusion.Diagnostics;

[Collection("Instrumentation")]
public sealed class FusionActivityExecutionDiagnosticListenerTests : FusionTestBase
{
    private const string BatchOperationCountTag = "graphql.source_schema.batch.operation_count";

    [Fact]
    public async Task Track_Events_Of_A_Simple_Query_Default()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation());

            // act
            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task Allow_Document_To_Be_Captured()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
            {
                o.Scopes = FusionActivityScopes.All;
                o.IncludeDocument = true;
            }));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("query SayHelloOperation { sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task Ensure_That_The_Validation_Activity_Has_An_Error_Status()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
            {
                o.Scopes = FusionActivityScopes.All;
                o.IncludeDocument = true;
            }));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("query SayHelloOperation { sayHello_ }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task AnalyzeComplexity_Should_RecordCostTags_When_ScopeIsEnabled()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(
                o => o.Scopes = FusionActivityScopes.AnalyzeComplexity));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task AnalyzeComplexity_Should_NotRecordSpan_When_ScopeIsDisabled()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(
                o => o.Scopes = FusionActivityScopes.ExecuteRequest));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.Exported
                .Select(a => a.OperationName)
                .OrderBy(n => n, StringComparer.Ordinal)
                .MatchInlineSnapshot(
                    """
                    [
                      "GraphQL Operation",
                      "Microsoft.AspNetCore.Hosting.HttpRequestIn",
                      "System.Net.Http.HttpRequestOut"
                    ]
                    """);
        }
    }

    [Fact]
    public async Task Cause_A_Resolver_Error_That_Deletes_The_Whole_Result()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
            {
                o.Scopes = FusionActivityScopes.All;
                o.IncludeDocument = true;
            }));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("query SayHelloOperation { causeFatalError }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task Source_Schema_Transport_Error()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>(),
                isOffline: true);

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
            {
                o.Scopes = FusionActivityScopes.All;
                o.IncludeDocument = true;
            }));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("query SayHelloQuery { sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            MatchSnapshotWithoutStackFrames(activities);
        }
    }

    [Fact]
    public async Task Track_Events_Of_A_Query_With_Multiple_Sources()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<QueryA>());

            using var server2 = CreateSourceSchema(
                "b",
                b => b.AddQueryType<QueryB>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1),
                ("b", server2)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello sayGoodbye }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task StepSpan_Should_ReportTheOperationCount_When_TheStepBatchesOperations()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<BatchSourceSchemaA.Query>());

            using var server2 = CreateSourceSchema(
                "b",
                b => b.AddQueryType<BatchSourceSchemaB.Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1),
                ("b", server2)
            ],
            configureGatewayBuilder: b => b
                .AddInstrumentation(o => o.Scopes = FusionActivityScopes.All)
                .ModifyPlannerOptions(o => o.EnableRequestGrouping = true));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            // Both root selections read from the same source schema, so their two operations are
            // sent by one step.
            var request = OperationRequestBuilder.New()
                .SetDocument("{ first { rating } second { deliveryEstimate } }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            var batchStep = Assert.Single(
                activities.Exported,
                a => a.GetTagItem(BatchOperationCountTag) is not null);
            Assert.Equal(2, batchStep.GetTagItem(BatchOperationCountTag));
        }
    }

    [Fact]
    public async Task StepSpan_Should_TagStandaloneApolloOperation()
    {
        // arrange
        using var server = CreateSourceSchema(
            "a",
            b => b.AddQueryType<Query>());
        using var gateway = await CreateCompositeSchemaAsync([("a", server)]);
        var executor = await gateway.Services.GetRequestExecutorAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        var schema = (FusionSchemaDefinition)executor.Schema;
        var planned = PlanOperationForDiagnostics(schema, "{ sayHello }");
        var operationNode = Assert.Single(planned.AllNodes.OfType<OperationExecutionNode>());
        var operationDocument =
            """
            query ApolloProducts($representations: [_Any!]!) {
              _entities(representations: $representations) {
                ... on Product {
                  name
                }
              }
            }
            """u8.ToArray();
        var operation = new OperationSourceText(
            "ApolloProducts",
            OperationType.Query,
            operationDocument,
            OperationSourceTextHash.Compute(operationDocument));
        var apolloNode = ApolloOperationExecutionNode.CreateFromParser(
            operationNode.Id,
            operation,
            "Product",
            "a",
            operationNode.Target,
            [],
            [],
            operationNode.ResultSelectionSet,
            [],
            [],
            requiresFileUpload: false,
            schema);
        using var activity = new Activity("ApolloOperationSpanTest");
        activity.Start();

        // act
        ExecutePlanNodeSpan.SetSourceSchemaTags(activity, apolloNode, "a");

        // assert
        Assert.Equal("a", activity.GetTagItem("graphql.source_schema.name"));
        Assert.Equal(
            operation.Name,
            activity.GetTagItem("graphql.source_schema.operation.name"));
        Assert.Equal(
            $"sha256:{operation.Hash.Sha256}",
            activity.GetTagItem("graphql.source_schema.operation.hash"));
    }

    [Fact]
    public void StepSpan_Should_MapEveryExecutionNodeTypeToAKindValue()
    {
        // The subscription event path routes EventStream nodes through the step span,
        // so every execution node type must resolve to a kind value instead of
        // failing the node's execution with a missing dictionary entry.
        foreach (var nodeType in Enum.GetValues<ExecutionNodeType>())
        {
            Assert.True(
                ExecutePlanNodeSpan.KindValues.TryGetValue(nodeType, out var kind),
                $"Missing step kind value for execution node type '{nodeType}'.");
            Assert.False(string.IsNullOrEmpty(kind));
        }

        Assert.Equal(
            "event_stream",
            ExecutePlanNodeSpan.KindValues[ExecutionNodeType.EventStream]);
    }

    [Fact]
    public async Task PersistedOperation_LoadsFromStorage_DefaultScopes()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            var storage = new InMemoryOperationDocumentStorage();
            storage.Add("say-hello-persisted-id", "{ sayHello }");

            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b
                .AddInstrumentation()
                .ConfigureSchemaServices(
                    (_, s) => s.AddSingleton<IOperationDocumentStorage>(storage))
                .UsePersistedOperationPipeline());

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            // act
            await executor.ExecuteAsync(
                OperationRequest.FromId("say-hello-persisted-id"),
                TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task DocumentNotFoundInStorage_RecordsEvent()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b
                .AddInstrumentation(o => o.Scopes = FusionActivityScopes.All)
                .ConfigureSchemaServices(
                    (_, s) => s.AddSingleton<IOperationDocumentStorage>(new NoopOperationDocumentStorage()))
                .UsePersistedOperationPipeline());

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocumentId("a8c5e2f1d3b4a6e7c9d0f1a2b3c4d5e6")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task UntrustedDocumentRejected_RecordsEvent()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b
                .AddInstrumentation(o => o.Scopes = FusionActivityScopes.All)
                .ModifyRequestOptions(o => o.PersistedOperations.OnlyAllowPersistedDocuments = true)
                .ConfigureSchemaServices(
                    (_, s) => s.AddSingleton<IOperationDocumentStorage>(new NoopOperationDocumentStorage()))
                .UsePersistedOperationPipeline());

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task ParsingError_InvalidGraphQLDocument_ReportsErrorStatus()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task ValidationError_UnknownField_ReportsErrorStatus()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ unknownField123 }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task DefaultScopes_ExcludesExecuteRequestAndParseDocumentSpans()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation());

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    // The source schema rejects the value, so the coercion error is a source schema request
    // error: it carries no path, and its input position travels in the extensions. The gateway
    // relays it verbatim as a root error and then fills the still unresolved greetMood field
    // with its standard "Unexpected Execution Error" fallback, which is the second recorded
    // error.
    [Fact]
    public async Task VariableCoercion_FailingScalar_RecordsErrorOnCoercionSpan()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b
                    .AddQueryType<Query>()
                    .AddType<MoodScalarType>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("query($mood: Mood!) { greetMood(mood: $mood) }")
                .SetVariableValues(
                    new Dictionary<string, object?> { { "mood", "happy" } })
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task AllScopes_IncludesAllSpans()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task RequestSpanDisplayName_Should_BeOperationType_When_OperationNameInSpanNameDisabled()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("query GetHeroName { sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            var requestSpan = activities.Exported
                .Single(a => a.OperationName == "GraphQL Operation");
            Assert.Equal("query", requestSpan.DisplayName);
        }
    }

    [Fact]
    public async Task RequestSpanDisplayName_Should_IncludeOperationName_When_OperationNameInSpanNameEnabledAndNamed()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
            {
                o.Scopes = FusionActivityScopes.All;
                o.IncludeOperationNameInSpanName = true;
            }));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("query GetHeroName { sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            var requestSpan = activities.Exported
                .Single(a => a.OperationName == "GraphQL Operation");
            Assert.Equal("query GetHeroName", requestSpan.DisplayName);
        }
    }

    [Fact]
    public async Task RequestSpanDisplayName_Should_FallBackToOperationType_When_OperationNameInSpanNameEnabledAndAnonymous()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
            {
                o.Scopes = FusionActivityScopes.All;
                o.IncludeOperationNameInSpanName = true;
            }));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            var requestSpan = activities.Exported
                .Single(a => a.OperationName == "GraphQL Operation");
            Assert.Equal("query", requestSpan.DisplayName);
        }
    }

    [Fact]
    public async Task CustomScopes_OnlyValidateAndPlan_LimitsSpans()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<Query>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.ValidateDocument
                    | FusionActivityScopes.PlanOperation));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact(Skip = "This is flaky")]
    public async Task MultipleSources_HttpRequestError_MarksNodeSpanAsError()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<QueryA>());

            using var server2 = CreateSourceSchema(
                "b",
                b => b.AddQueryType<QueryB>(),
                isOffline: true);

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1),
                ("b", server2)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
            {
                o.Scopes = FusionActivityScopes.All;
                o.IncludeDocument = true;
            }));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ sayHello sayGoodbye }")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task MultipleSources_SourceSchemaResolverError_RecordsDeeplyNestedError()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            var coordination = new DeepErrorCoordination();

            using var server1 = CreateSourceSchema(
                "a",
                b => b.AddQueryType<QueryAWithSignal>(),
                configureServices: s => s.AddSingleton(coordination));

            using var server2 = CreateSourceSchema(
                "b",
                b => b.AddQueryType<QueryBWithDeepError>(),
                configureServices: s => s.AddSingleton(coordination));

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1),
                ("b", server2)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
            {
                o.Scopes = FusionActivityScopes.All;
                o.IncludeDocument = true;
            }));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        sayHello
                        deepB {
                            deeperB {
                                causeFatalError
                            }
                        }
                    }
                    """)
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task DocumentCache_SecondExecution_RecordsCacheHitEvent()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "a",
            b => b.AddQueryType<Query>());

        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

        var executor = await gateway.Services.GetRequestExecutorAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        // act - execute twice so second uses cached document
        var request = OperationRequestBuilder.New()
            .SetDocument("{ sayHello }")
            .SetDocumentHash(new OperationDocumentHash("abc", "sha256", HashFormat.Hex))
            .Build();

        await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        using (CaptureActivities(out var activities))
        {
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task SubscriptionEvent_Records_Subscription_Event_Span()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b
                    .AddQueryType<Query>()
                    .AddSubscriptionType<Subscription>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            // act
            await using var result = await executor.ExecuteAsync(
                "subscription OnMessageSubscription { onMessage }",
                TestContext.Current.CancellationToken);
            await using var responseStream = result.ExpectResponseStream();
            var results = responseStream.ReadResultsAsync().GetAsyncEnumerator(cts.Token);

            try
            {
                Assert.True(await results.MoveNextAsync());
            }
            finally
            {
                await results.DisposeAsync();
            }

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact(Skip = "Errors are not correctly triggered")]
    public async Task SubscriptionEventError_Records_Subscription_Event_Error()
    {
        using var cts = new CancellationTokenSource(5000);

        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b
                    .AddQueryType<Query>()
                    .AddSubscriptionType<Subscription>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            // act
            await using var result = await executor.ExecuteAsync(
                "subscription OnFailingMessageSubscription { onFailingMessage }",
                TestContext.Current.CancellationToken);
            await using var responseStream = result.ExpectResponseStream();
            var results = responseStream.ReadResultsAsync().GetAsyncEnumerator(cts.Token);

            try
            {
                Assert.True(await results.MoveNextAsync());
            }
            finally
            {
                await results.DisposeAsync();
            }

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task SubscriptionRequestFails_When_SourceSchema_Is_Offline()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b
                    .AddQueryType<Query>()
                    .AddSubscriptionType<Subscription>(),
                isOffline: true);

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            // act
            await using var result = await executor.ExecuteAsync(
                "subscription OnMessageSubscription { onMessage }",
                TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task SubscriptionRequestFails_When_SourceSchema_Rejects_Subscription()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            using var server1 = CreateSourceSchema(
                "a",
                b => b
                    .AddQueryType<Query>()
                    .AddSubscriptionType<Subscription>());

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", server1)
            ],
            configureGatewayBuilder: b => b.AddInstrumentation(o =>
                o.Scopes = FusionActivityScopes.All));

            var executor = await gateway.Services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            // act
            await using var result = await executor.ExecuteAsync(
                "subscription OnRejectedMessageSubscription { onRejectedMessage }",
                TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    public static class BatchSourceSchemaA
    {
        [EntityKey("id")]
        public record Product(int Id);

        public sealed class Query
        {
            public Product GetFirst() => new(1);

            public Product GetSecond() => new(2);
        }
    }

    public static class BatchSourceSchemaB
    {
        [EntityKey("id")]
        public record Product(int Id)
        {
            public int Rating => Id + 4;

            public int DeliveryEstimate => Id + 1;
        }

        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Product GetProductById(int id) => new(id);
        }
    }

    public class Query
    {
        public string SayHello() => "hello";

        public string CauseFatalError(IResolverContext context)
            => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("fail")
                    .SetCode("CUSTOM_ERROR_CODE")
                    .SetPath(context.Path)
                    .Build());

        public Deep Deep() => new();

        public string GreetMood([GraphQLType<MoodScalarType>] string mood)
            => $"Greetings, {mood}!";
    }

    public sealed class MoodScalarType : StringType
    {
        public MoodScalarType()
            : base("Mood")
        {
        }

        protected override string OnCoerceInputLiteral(StringValueNode valueLiteral)
            => throw new FormatException(
                $"'{valueLiteral.Value}' is not a recognized mood.");

        protected override string OnCoerceInputValue(JsonElement inputValue, IFeatureProvider context)
            => throw new FormatException(
                $"'{inputValue.GetString()}' is not a recognized mood.");
    }

    [GraphQLName("Query")]
    public class QueryA
    {
        public string SayHello() => "hello";
    }

    [GraphQLName("Query")]
    public class QueryAWithSignal
    {
        public string SayHello([Service] DeepErrorCoordination coordination)
        {
            coordination.SignalSourceACompleted();
            return "hello";
        }
    }

    [GraphQLName("Query")]
    public class QueryB
    {
        public string SayGoodbye() => "goodbye";
    }

    [GraphQLName("Query")]
    public class QueryBWithDeepError
    {
        public string SayGoodbye() => "goodbye";

        public DeepB DeepB() => new();
    }

    public class DeepB
    {
        public DeeperB DeeperB() => new();
    }

    public class DeeperB
    {
        public async Task<string> CauseFatalError(
            IResolverContext context,
            [Service] DeepErrorCoordination coordination)
        {
            await coordination.WaitForSourceACompletedAsync();

            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("deep fail")
                    .SetCode("CUSTOM_ERROR_CODE")
                    .SetPath(context.Path)
                    .Build());
        }
    }

    public sealed class DeepErrorCoordination
    {
        private readonly TaskCompletionSource _sourceACompleted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SignalSourceACompleted()
            => _sourceACompleted.TrySetResult();

        public Task WaitForSourceACompletedAsync()
            => _sourceACompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    public class Deep
    {
        public Deeper Deeper() => new();

        public string CauseFatalError(IResolverContext context)
            => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("fail")
                    .SetCode("CUSTOM_ERROR_CODE")
                    .SetPath(context.Path)
                    .Build());
    }

    public class Deeper
    {
        public Deep[] Deeps() => [new Deep()];
    }

    public class Subscription
    {
        public async IAsyncEnumerable<string> OnMessageStream()
        {
            yield return "hello";
            await Task.CompletedTask;
        }

        [Subscribe(With = nameof(OnMessageStream))]
        public string OnMessage([EventMessage] string message) => message;

        public async IAsyncEnumerable<string> OnFailingMessageStream()
        {
            yield return "hello";
            await Task.CompletedTask;
        }

        [Subscribe(With = nameof(OnFailingMessageStream))]
        public string OnFailingMessage([EventMessage] string message, IResolverContext context)
            => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Subscription event failed.")
                    .SetCode("CUSTOM_ERROR_CODE")
                    .SetPath(context.Path)
                    .Build());

        public IAsyncEnumerable<string> OnRejectedMessageStream()
            => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Subscription rejected.")
                    .SetCode("CUSTOM_ERROR_CODE")
                    .Build());

        [Subscribe(With = nameof(OnRejectedMessageStream))]
        public string OnRejectedMessage([EventMessage] string message) => message;
    }

    private sealed class NoopOperationDocumentStorage : IOperationDocumentStorage
    {
        public ValueTask<IOperationDocument?> TryReadAsync(
            OperationDocumentId documentId,
            CancellationToken cancellationToken = default)
            => new(default(IOperationDocument));

        public ValueTask SaveAsync(
            OperationDocumentId documentId,
            IOperationDocument document,
            CancellationToken cancellationToken = default)
            => default;
    }

    private sealed class InMemoryOperationDocumentStorage : IOperationDocumentStorage
    {
        private readonly Dictionary<string, DocumentNode> _cache = [];

        public void Add(string id, string document)
            => _cache[id] = Utf8GraphQLParser.Parse(document);

        public ValueTask<IOperationDocument?> TryReadAsync(
            OperationDocumentId documentId,
            CancellationToken cancellationToken = default)
        {
            if (_cache.TryGetValue(documentId.Value, out var document))
            {
                return new ValueTask<IOperationDocument?>(new OperationDocument(document));
            }

            return new ValueTask<IOperationDocument?>(default(IOperationDocument));
        }

        public ValueTask SaveAsync(
            OperationDocumentId documentId,
            IOperationDocument document,
            CancellationToken cancellationToken = default)
        {
            _cache[documentId.Value] = Utf8GraphQLParser.Parse(document.AsSpan());
            return default;
        }
    }

    private static OperationPlan PlanOperationForDiagnostics(
        FusionSchemaDefinition schema,
        string operationText)
    {
        var pool = new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
            new DefaultPooledObjectPolicy<OrderedDictionary<string, List<FieldSelectionNode>>>());
        var operationDocument = Utf8GraphQLParser.Parse(operationText);
        var rewriter = new DocumentRewriter(schema);
        var rewritten = rewriter.RewriteDocument(operationDocument, operationName: null);
        var operation = rewritten.Definitions.OfType<OperationDefinitionNode>().First();
        var compiler = new OperationCompiler(schema, pool);
        var planner = new OperationPlanner(
            schema,
            compiler,
            new PolicyResolver(new BuiltInPolicyProvider(), []));

        return planner.CreatePlan("123456789101112", "123456789101112", "123456789101112", operation);
    }

    private static void MatchSnapshotWithoutStackFrames(Capture activities)
    {
        // The frames of an exception stack trace depend on the build configuration, on runtime
        // async (net11.0 only) and on code coverage instrumentation. The snapshot keeps the
        // first line of each stack trace, which is the exception type and message.
        var serializer = Newtonsoft.Json.JsonSerializer.Create(
            new JsonSerializerSettings { Converters = { new StringEnumConverter() } });
        var capture = JObject.FromObject(activities, serializer);

        foreach (var tag in capture
            .SelectTokens("$..Tags[?(@.Key == 'exception.stacktrace')]")
            .ToList())
        {
            var stackTrace = (string)tag["Value"]!;
            tag["Value"] = stackTrace.Split(Environment.NewLine)[0];
        }

        capture.ToString(Formatting.Indented).MatchSnapshot();
    }
}
