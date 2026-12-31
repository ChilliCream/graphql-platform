using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Language;
using HotChocolate.PersistedOperations;
using HotChocolate.Resolvers;
using HotChocolate.Subscriptions;
using HotChocolate.Types;
using static CookieCrumble.TestEnvironment;
using static HotChocolate.Diagnostics.ActivityTestHelper;

namespace HotChocolate.Diagnostics;

[Collection("Instrumentation")]
public sealed partial class ActivityExecutionDiagnosticListenerTests
{
    [Fact]
    public async Task Track_Events_Of_A_Simple_Query_Default()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation()
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ sayHello }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task Allow_Document_To_Be_Captured()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.All;
                    o.IncludeDocument = true;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "query SayHelloOperation { sayHello }",
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task Ensure_That_The_Validation_Activity_Has_An_Error_Status()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.All;
                    o.IncludeDocument = true;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "query SayHelloOperation { sayHello_ }",
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task Cause_A_Resolver_Error_That_Deletes_The_Whole_Result()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.All;
                    o.IncludeDocument = true;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "query SayHelloOperation { causeFatalError }",
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task PersistedOperation_LoadsFromStorage_DefaultScopes()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            var storage = new InMemoryOperationDocumentStorage();
            storage.Add("say-hello-persisted-id", "{ sayHello }");

            var services = new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation()
                .AddQueryType<SimpleQuery>()
                .UsePersistedOperationPipeline()
                .ConfigureSchemaServices(
                    s => s.AddSingleton<IOperationDocumentStorage>(storage))
                .Services
                .BuildServiceProvider();

            var executor = await services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            // act
            await executor.ExecuteAsync(
                OperationRequest.FromId("say-hello-persisted-id"),
                TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task DocumentNotFoundInStorage_RecordsEvent()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            var services = new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .UsePersistedOperationPipeline()
                .ConfigureSchemaServices(
                    s => s.AddSingleton<IOperationDocumentStorage>(new NoopOperationDocumentStorage()))
                .Services
                .BuildServiceProvider();

            var executor = await services.GetRequestExecutorAsync(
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
            var services = new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ModifyRequestOptions(o => o.PersistedOperations.OnlyAllowPersistedDocuments = true)
                .UsePersistedOperationPipeline()
                .ConfigureSchemaServices(
                    s => s.AddSingleton<IOperationDocumentStorage>(new NoopOperationDocumentStorage()))
                .Services
                .BuildServiceProvider();

            var executor = await services.GetRequestExecutorAsync(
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
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ sayHello", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task ValidationError_UnknownField_ReportsErrorStatus()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ unknownField123 }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    // TODO: Not sure if we want this
    [Fact]
    public async Task DefaultScopes_ExcludesExecuteRequestAndParseDocumentSpans()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation()
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ sayHello }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task AllScopes_IncludesExecuteRequestAndParseDocumentSpans()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ sayHello }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task RequestSpanDisplayName_Should_BeOperationType_When_OperationNameInSpanNameDisabled()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "query GetHeroName { sayHello }",
                    cancellationToken: TestContext.Current.CancellationToken);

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
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.All;
                    o.IncludeOperationNameInSpanName = true;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "query GetHeroName { sayHello }",
                    cancellationToken: TestContext.Current.CancellationToken);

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
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.All;
                    o.IncludeOperationNameInSpanName = true;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ sayHello }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            var requestSpan = activities.Exported
                .Single(a => a.OperationName == "GraphQL Operation");
            Assert.Equal("query", requestSpan.DisplayName);
        }
    }

    [Fact]
    public async Task CustomScopes_OnlyValidateAndCompile_LimitsSpans()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                    o.Scopes = ActivityScopes.ValidateDocument | ActivityScopes.CompileOperation)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ sayHello }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task ExecuteOperationSpan_Should_Be_Exported_When_Cancelled_Without_RequestSpan()
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(guard.Token);

        using (CaptureActivities(out var activities))
        {
            // arrange
            // only the operation scope is instrumented, so there is no request span (and no
            // HTTP request span to reuse) to drain a deferred operation span. The operation
            // span must finalize itself on cancellation instead of leaking.
            var signal = new ResolverCancellationSignal();
            var services = new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.ExecuteOperation)
                .AddQueryType<SimpleQuery>()
                .Services
                .AddSingleton(signal)
                .BuildServiceProvider();

            var executor = await services.GetRequestExecutorAsync(cancellationToken: guard.Token);

            var request = OperationRequestBuilder.New()
                .SetDocument("{ blockUntilCancelled }")
                .Build();

            // act
            // start the request, wait until the resolver is executing, then abort the request
            var executeTask = ExecuteAndIgnoreCancellationAsync(executor, request, requestCts.Token);
            await signal.Entered.Task.WaitAsync(guard.Token);
            await requestCts.CancelAsync();
            await executeTask;

            // assert
            // the operation span was exported, proving it completed instead of leaking. Without a
            // request span an in-flight cancellation cannot be told apart from an execution
            // timeout, so it is recorded as Error.
            var operationSpan = activities.Exported
                .Single(a => a.OperationName == "GraphQL Operation Execution");
            Assert.Equal(ActivityStatusCode.Error, operationSpan.Status);
        }
    }

    [Fact]
    public async Task ResolverError_AtRootLevel_MarksOperationAsError()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.All;
                    o.IncludeDocument = true;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ causeFatalError }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task ResolverError_DeepInTree_MarksNestedFieldAsError()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.All;
                    o.IncludeDocument = true;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    """
                    {
                        deep {
                            deeper {
                                deeps {
                                    deeper {
                                        deeps {
                                            causeFatalError
                                        }
                                    }
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task MaxErrorEvents_CapsErrorEventsOnRootSpan()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.ExecuteRequest | ActivityScopes.ExecuteOperation;
                    o.MaxErrorEvents = 2;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "{ failingItems(count: 5) { fail } }",
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task GraphQLError_WithExtensionsCode_SetsErrorTypeFromCode()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ causeCodedError }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task GraphQLError_WithoutExtensionsCode_FallsBackToExecutionError()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                    o.Scopes = ActivityScopes.ExecuteRequest | ActivityScopes.ResolveFieldValue)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ causeUncodedError }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task ResolverException_OnNullableField_SetsErrorTypeToExceptionTypeName()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "{ throwInvalidOperation }",
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task ComplexityAnalysis_Enabled_RecordsCostInSpan()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                    o.Scopes = ActivityScopes.All)
                .AddCostAnalyzer()
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync("{ sayHello }", cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task CostAnalyzer_RejectedRequest_ReportsOperationFromNormalizedDocument()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange
            var services = new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                    o.Scopes = ActivityScopes.All)
                .AddCostAnalyzer()
                .ModifyCostOptions(o => o.MaxTypeCost = 0)
                .AddQueryType<SimpleQuery>()
                .UseRequest(
                    next => context =>
                    {
                        context.OperationDocumentInfo.NormalizedDocument =
                            Utf8GraphQLParser.Parse("query GetHello { sayHello }");
                        return next(context);
                    },
                    key: "TestNormalizedDocument",
                    after: WellKnownRequestMiddleware.DocumentValidationMiddleware)
                .Services
                .BuildServiceProvider();

            var executor = await services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            var request = OperationRequestBuilder.New()
                .SetDocument("query GetHello { sayHello } query Other { sayHello }")
                .SetOperationName("Other")
                .Build();

            // act
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task DataLoader_BatchExecution_RecordsBatchSpan()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "{ dataLoader(key: \"abc\") }",
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task DataLoader_BatchExecution_With_Keys_RecordsBatchSpan()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o =>
                {
                    o.Scopes = ActivityScopes.All;
                    o.IncludeDataLoaderKeys = true;
                })
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    "{ dataLoader(key: \"abc\") }",
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task VariableCoercion_FailingScalar_RecordsErrorOnCoercionSpan()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<MoodQuery>()
                .AddType<MoodScalarType>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument("query($mood: Mood!) { greetMood(mood: $mood) }")
                        .SetVariableValues(
                            new Dictionary<string, object?> { { "mood", "happy" } })
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    [Fact]
    public async Task VariableCoercion_WithAllScopes_RecordsCoercionSpan()
    {
        using (CaptureActivities(out var activities))
        {
            // arrange & act
            await new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument("query($name: String!) { greeting(name: $name) }")
                        .SetVariableValues(
                            new Dictionary<string, object?> { { "name", "World" } })
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task DocumentCache_SecondExecution_RecordsCacheHitEvent()
    {
        // arrange
        var services = new ServiceCollection()
            .AddGraphQL()
            .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
            .AddQueryType<SimpleQuery>()
            .Services
            .BuildServiceProvider();

        var executor = await services.GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request = OperationRequestBuilder.New()
            .SetDocument("{ sayHello }")
            .SetDocumentHash(new OperationDocumentHash("abc", "sha256", HashFormat.Hex))
            .Build();

        // act - execute twice so second uses cached document
        await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        using (CaptureActivities(out var activities))
        {
            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            activities.MatchSnapshot();
        }
    }

    [Fact]
    public async Task SubscriptionEvent_Records_Subscription_Event_Span()
    {
        using var cts = new CancellationTokenSource(5000);

        using (CaptureActivities(out var activities))
        {
            // arrange
            var services = new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .AddSubscriptionType<SimpleSubscription>()
                .AddInMemorySubscriptions()
                .Services
                .BuildServiceProvider();

            var executor = await services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);
            var sender = services.GetRequiredService<ITopicEventSender>();

            await using var result = await executor.ExecuteAsync(
                "subscription OnMessageSubscription { onMessage }",
                TestContext.Current.CancellationToken);
            await using var responseStream = result.ExpectResponseStream();

            var results = responseStream.ReadResultsAsync().GetAsyncEnumerator(cts.Token);

            try
            {
                var moveNext = results.MoveNextAsync().AsTask();
                await sender.SendAsync("OnMessage", "hello", cts.Token);
                Assert.True(await moveNext);
                await sender.CompleteAsync("OnMessage");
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
    public async Task SubscriptionEventError_Records_Subscription_Event_Error()
    {
        using var cts = new CancellationTokenSource(5000);

        using (CaptureActivities(out var activities))
        {
            // arrange
            var services = new ServiceCollection()
                .AddGraphQL()
                .AddInstrumentation(o => o.Scopes = ActivityScopes.All)
                .AddQueryType<SimpleQuery>()
                .AddSubscriptionType<SimpleSubscription>()
                .AddInMemorySubscriptions()
                .Services
                .BuildServiceProvider();

            var executor = await services.GetRequestExecutorAsync(
                cancellationToken: TestContext.Current.CancellationToken);
            var sender = services.GetRequiredService<ITopicEventSender>();

            await using var result = await executor.ExecuteAsync(
                "subscription OnFailingMessageSubscription { onFailingMessage }",
                TestContext.Current.CancellationToken);
            await using var responseStream = result.ExpectResponseStream();

            var results = responseStream.ReadResultsAsync().GetAsyncEnumerator(cts.Token);

            try
            {
                var moveNext = results.MoveNextAsync().AsTask();
                await sender.SendAsync("OnFailingMessage", "hello", cts.Token);
                Assert.True(await moveNext);
                await sender.CompleteAsync("OnFailingMessage");
            }
            finally
            {
                await results.DisposeAsync();
            }

            // assert
            activities.MatchSnapshot(Postfix([NET11_0]));
        }
    }

    private static async Task ExecuteAndIgnoreCancellationAsync(
        IRequestExecutor executor,
        IOperationRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await executor.ExecuteAsync(request, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // expected: the request was aborted while the resolver was in flight
        }
    }

    public class SimpleQuery
    {
        public string SayHello() => "hello";

        public async Task<string> BlockUntilCancelled(
            IResolverContext context,
            [Service] ResolverCancellationSignal signal)
        {
            // signal that execution reached the resolver, then block until the request
            // is aborted (the request abort token fires)
            signal.Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
            return "unreachable";
        }

        public string Greeting(string name) => $"Hello, {name}!";

        public string CauseFatalError(IResolverContext context)
            => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("fail")
                    .SetCode("CUSTOM_ERROR_CODE")
                    .SetPath(context.Path)
                    .Build());

        public string CauseUncodedError(IResolverContext context)
            => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("fail")
                    .SetPath(context.Path)
                    .Build());

        public string CauseCodedError(IResolverContext context)
            => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("invalid input")
                    .SetCode("INVALID_INPUT")
                    .SetPath(context.Path)
                    .Build());

        public string? ThrowInvalidOperation()
            => throw new InvalidOperationException("custom resolver failure");

        public IEnumerable<FailingItem> FailingItems(int count)
        {
            for (var i = 0; i < count; i++)
            {
                yield return new FailingItem(i);
            }
        }

        public Deep Deep() => new();

        public Task<string?> DataLoader(CustomDataLoader dataLoader, string key)
            => dataLoader.LoadAsync(key);
    }

    public sealed class ResolverCancellationSignal
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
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

    public class MoodQuery
    {
        public string GreetMood([GraphQLType<MoodScalarType>] string mood)
            => $"Greetings, {mood}!";
    }

    public class FailingItem(int index)
    {
        public int Index { get; } = index;

        public string? Fail(IResolverContext context)
            => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage($"fail-{Index}")
                    .SetCode("CUSTOM_ERROR_CODE")
                    .SetPath(context.Path)
                    .Build());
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

    public class SimpleSubscription
    {
        [Subscribe]
        public string OnMessage([EventMessage] string message) => message;

        [Subscribe]
        public string OnFailingMessage([EventMessage] string message)
            => throw new InvalidOperationException("Subscription event failed.");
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
}
