using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using HotChocolate.Execution;
using HotChocolate.Fusion.Configuration;
using HotChocolate.Fusion.Diagnostics;
using HotChocolate.Fusion.Execution;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Subscriptions;

public sealed class EventStreamCursorTests
{
    private const string RecordingBrokerName = "recording";

    [Fact]
    public async Task Subscribe_Should_DeliverEvent_When_OnlyAnotherBrokerHasTopicValueValidator()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateArgumentTopicExecutionSchemaDocument(),
            hub);
        services.AddKeyedSingleton<IEventStreamTopicValueValidator>(
            "other",
            new RefusingTopicValueValidator("refused"));
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        var events = await CollectEventsAsync(
            executor,
            """
            subscription {
              onBookChanged(bookId: "refused") {
                id
              }
            }
            """,
            count: 1,
            cts.Token);

        // assert
        Assert.Equal(1, hub.CreatedBrokers);
        events.Single().MatchInlineSnapshot(
            """
            {
              "data": {
                "onBookChanged": {
                  "id": 1
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Subscribe_Should_DisposeBrokerAndEndScope_When_StartFailsAsynchronously()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub { FailStartAsynchronously = true };
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: false),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged {
                id
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Unexpected Execution Error"
                }
              ]
            }
            """);
        Assert.Equal(1, hub.DisposedBrokers);
        Assert.Equal(1, hub.EndedSubscriptionScopes);
        Assert.Equal(1, hub.ReportedExecutionNodeErrors);
    }

    [Fact]
    public async Task Subscribe_Should_DisposeBrokerSubscription_When_StreamIsNeverRead()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: false),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged {
                id
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // act
        await result.DisposeAsync();

        // assert
        Assert.Equal(1, hub.DisposedSubscriptions);
        Assert.Equal(1, hub.DisposedBrokers);
        Assert.Equal(1, hub.EndedSubscriptionScopes);
    }

    [Fact]
    public async Task Subscribe_Should_DisposeBroker_When_BrokerRejectsCursor()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: true),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged(after: "rejected") {
                id
              }
            }
            """,
            cts.Token);

        // assert
        Assert.Equal(1, hub.CreatedBrokers);
        Assert.Equal(1, hub.DisposedBrokers);
    }

    [Fact]
    public async Task Subscribe_Should_DisposeBroker_When_CancellationCallbackFails()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub { FailCancellationCallback = true };
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: false),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        var exception = await Assert.ThrowsAsync<AggregateException>(
            () => CollectEventsAsync(
                executor,
                """
                subscription {
                  onBookChanged {
                    id
                  }
                }
                """,
                count: 1,
                cts.Token));

        // assert
        var innerException = Assert.Single(exception.InnerExceptions);
        Assert.Equal("The cancellation callback failed.", innerException.Message);
        Assert.Equal(1, hub.DisposedBrokers);
    }

    [Fact]
    public async Task Subscribe_Should_DisposeBroker_When_EventStreamDisposalFails()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub { FailEventStreamDisposal = true };
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: false),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CollectEventsAsync(
                executor,
                """
                subscription {
                  onBookChanged {
                    id
                  }
                }
                """,
                count: 1,
                cts.Token));

        // assert
        Assert.Equal("The event stream could not be disposed.", exception.Message);
        Assert.Equal(1, hub.DisposedBrokers);
    }

    [Fact]
    public async Task Subscribe_Should_EmitBase64CursorPerEvent_When_BrokerProvidesCursor()
    {
        // arrange
        var topic = CreateTopic();
        var publisher = new InMemoryEventStreamBrokerHub();
        var services = CreateServices(topic, publisher);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var events = CollectEventsAsync(
            executor,
            """
            subscription {
              onBookChanged {
                id
                title
                cursor
              }
            }
            """,
            count: 2,
            cts.Token);

        await WaitForSubscribersAsync(publisher, topic, count: 1, cts.Token);

        // act
        await publisher.PublishAsync(
            topic,
            CreateMessage("""{"id":1,"title":"One"}"""u8, "Y3Vyc29yLTE="u8),
            cts.Token);
        await publisher.PublishAsync(
            topic,
            CreateMessage("""{"id":2,"title":"Two"}"""u8, "Y3Vyc29yLTI="u8),
            cts.Token);

        // assert
        string.Join("\n---\n", await events).MatchInlineSnapshot(
            """
            {
              "data": {
                "onBookChanged": {
                  "id": 1,
                  "title": "One",
                  "cursor": "Y3Vyc29yLTE="
                }
              }
            }
            ---
            {
              "data": {
                "onBookChanged": {
                  "id": 2,
                  "title": "Two",
                  "cursor": "Y3Vyc29yLTI="
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Subscribe_Should_EndSubscriptionScope_When_BrokerDisposalFails()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub { FailBrokerDisposal = true };
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: true),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged(after: "rejected") {
                id
              }
            }
            """,
            cts.Token);

        // assert
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The cursor is invalid."
                }
              ]
            }
            """);
        var exception = Assert.IsType<InvalidOperationException>(hub.RequestException);
        Assert.Equal("The broker could not be disposed.", exception.Message);
        Assert.Equal(1, hub.EndedSubscriptionScopes);
    }

    [Fact]
    public async Task Subscribe_Should_EndSubscriptionScope_When_BrokerRejectsCursor()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: true),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged(after: "rejected") {
                id
              }
            }
            """,
            cts.Token);

        // assert
        Assert.Equal(1, hub.StartedSubscriptionScopes);
        Assert.Equal(1, hub.EndedSubscriptionScopes);
    }

    [Fact]
    public async Task Subscribe_Should_Error_When_BrokerRejectsCursor()
    {
        // arrange
        var topic = CreateTopic();
        var publisher = new InMemoryEventStreamBrokerHub();
        var services = CreateServices(topic, publisher);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged(after: "not-base64") {
                id
                cursor
              }
            }
            """,
            cts.Token);

        // assert
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The cursor is invalid."
                }
              ]
            }
            """);
        Assert.Equal(0, publisher.GetSubscriberCount(topic));
    }

    [Fact]
    public async Task Subscribe_Should_KeepMessageAndExtensions_When_StartThrowsGraphQLException()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub { FailStartWithGraphQLException = true };
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: false),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged {
                id
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The topic is not available.",
                  "extensions": {
                    "code": "TOPIC_UNAVAILABLE",
                    "topic": "events"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Subscribe_Should_NotCreateBroker_When_TopicCannotBeResolved()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateUnresolvableTopicExecutionSchemaDocument(),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged {
                id
              }
            }
            """,
            cts.Token);

        // assert
        Assert.Equal(0, hub.CreatedBrokers);
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Unexpected Execution Error"
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Subscribe_Should_NotCreateBroker_When_TopicValueFromVariableIsRefused()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateArgumentTopicExecutionSchemaDocument(),
            hub);
        services.AddKeyedSingleton<IEventStreamTopicValueValidator>(
            RecordingBrokerName,
            new RefusingTopicValueValidator("refused"));
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = OperationRequestBuilder.New()
            .SetDocument(
                """
                subscription($bookId: String!) {
                  onBookChanged(bookId: $bookId) {
                    id
                  }
                }
                """)
            .SetVariableValues("""{ "bookId": "refused" }""")
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, cts.Token);

        // assert
        Assert.Equal(0, hub.CreatedBrokers);
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The value of the argument 'bookId' cannot be used in an event stream topic."
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Subscribe_Should_NotCreateBroker_When_TopicValueIsRefused()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateArgumentTopicExecutionSchemaDocument(),
            hub);
        services.AddKeyedSingleton<IEventStreamTopicValueValidator>(
            RecordingBrokerName,
            new RefusingTopicValueValidator("refused"));
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged(bookId: "refused") {
                id
              }
            }
            """,
            cts.Token);

        // assert
        Assert.Equal(0, hub.CreatedBrokers);
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The value of the argument 'bookId' cannot be used in an event stream topic."
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Subscribe_Should_ReleaseBroker_When_ClientAbortsDuringStart()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub { HoldStart = true };
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: false),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        var execution = executor.ExecuteAsync(
            """
            subscription {
              onBookChanged {
                id
              }
            }
            """,
            abort.Token);
        await hub.StartHeld.Task.WaitAsync(
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);

        // act
        await abort.CancelAsync();

        // assert
        await using var result = await execution.WaitAsync(
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The GraphQL request execution was canceled.",
                  "extensions": {
                    "code": "HC0049"
                  }
                }
              ]
            }
            """);
        Assert.IsType<OperationCanceledException>(hub.RequestException, exactMatch: false);
        Assert.Equal(0, hub.ReportedExecutionNodeErrors);
        Assert.Equal(1, hub.DisposedBrokers);
        Assert.Equal(1, hub.EndedSubscriptionScopes);
    }

    [Fact]
    public async Task Subscribe_Should_ReportAggregateException_When_SeveralDisposalsFail()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub
        {
            FailBrokerDisposal = true,
            FailSubscriptionScopeDisposal = true
        };
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: true),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookChanged(after: "rejected") {
                id
              }
            }
            """,
            cts.Token);

        // assert
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The cursor is invalid."
                }
              ]
            }
            """);
        var exception = Assert.IsType<AggregateException>(hub.RequestException);
        Assert.Equal(
            "One or more resources of the event stream subscription could not be disposed. "
            + "(The broker could not be disposed.) (The subscription scope could not be ended.)",
            exception.Message);
    }

    [Fact]
    public async Task Subscribe_Should_SetRequiresCursorTrue_When_CursorFieldIsConfigured()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: true),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await CollectEventsAsync(
            executor,
            """
            subscription {
              onBookChanged {
                id
              }
            }
            """,
            count: 1,
            cts.Token);

        // assert
        Assert.True(hub.RequiresCursor);
    }

    [Fact]
    public async Task Subscribe_Should_SetRequiresCursorFalse_When_CursorFieldIsNotConfigured()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub();
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: false),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        await CollectEventsAsync(
            executor,
            """
            subscription {
              onBookChanged {
                id
              }
            }
            """,
            count: 1,
            cts.Token);

        // assert
        Assert.False(hub.RequiresCursor);
    }

    [Fact]
    public async Task
        Subscribe_Should_ThrowAggregateException_When_EventStreamAndBrokerDisposalFail()
    {
        // arrange
        var hub = new RecordingEventStreamBrokerHub
        {
            FailBrokerDisposal = true,
            FailEventStreamDisposal = true
        };
        var services = CreateRecordingServices(
            CreateRequiresCursorExecutionSchemaDocument(includeCursor: false),
            hub);
        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // act
        var exception = await Assert.ThrowsAsync<AggregateException>(
            () => CollectEventsAsync(
                executor,
                """
                subscription {
                  onBookChanged {
                    id
                  }
                }
                """,
                count: 1,
                cts.Token));

        // assert
        Assert.Equal(
            "One or more resources of the event stream subscription could not be disposed. "
            + "(The event stream could not be disposed.) (The broker could not be disposed.)",
            exception.Message);
    }

    private static ServiceCollection CreateServices(
        string topic,
        InMemoryEventStreamBrokerHub publisher)
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        services.AddSingleton(publisher);
        services.AddSingleton<IInMemoryEventStreamPublisher>(publisher);
        services.AddInMemoryEventStreamBroker("memory");

        var builder = services
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(CreateExecutionSchemaDocument(topic));

        builder.Services.AddSingleton<ISourceSchemaClientFactory>(
            new TestSourceSchemaClientFactory());

        FusionSetupUtilities.Configure(
            builder,
            setup => setup.ClientConfigurationModifiers.Add(
                _ => new TestSourceSchemaClientConfiguration("EVENTS")));

        return services;
    }

    private static Task<List<string>> CollectEventsAsync(
        IRequestExecutor executor,
        string document,
        int count,
        CancellationToken cancellationToken)
        => CollectEventsAsync(
            executor,
            OperationRequestBuilder.New()
                .SetDocument(document)
                .Build(),
            count,
            cancellationToken);

    private static async Task<List<string>> CollectEventsAsync(
        IRequestExecutor executor,
        IOperationRequest request,
        int count,
        CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(request, cancellationToken);
        var stream = result.ExpectResponseStream();
        var events = new List<string>();

        await foreach (var operationResult in stream
            .ReadResultsAsync()
            .WithCancellation(cancellationToken))
        {
            events.Add(operationResult.ToJson());

            if (events.Count == count)
            {
                break;
            }
        }

        await result.DisposeAsync();
        return events;
    }

    private static async Task WaitForSubscribersAsync(
        InMemoryEventStreamBrokerHub publisher,
        string topic,
        int count,
        CancellationToken cancellationToken)
    {
        while (publisher.GetSubscriberCount(topic) < count)
        {
            await Task.Delay(10, cancellationToken);
        }
    }

    private static EventMessage CreateMessage(
        ReadOnlySpan<byte> body,
        ReadOnlySpan<byte> cursor)
    {
        var owner = MemoryPool<byte>.Shared.Rent(body.Length + cursor.Length);
        body.CopyTo(owner.Memory.Span);
        cursor.CopyTo(owner.Memory.Span[body.Length..]);

        return new EventMessage(
            owner,
            0..body.Length,
            body.Length..(body.Length + cursor.Length));
    }

    private static string CreateTopic()
        => "fusion." + Guid.NewGuid().ToString("N");

    private static DocumentNode CreateExecutionSchemaDocument(string topic)
        => Utf8GraphQLParser.Parse(
            $$"""
            schema {
              query: Query
              subscription: Subscription
            }

            type Query
              @fusion__type(schema: EVENTS) {
              field: String
                @fusion__field(schema: EVENTS)
            }

            type Subscription
              @fusion__type(schema: EVENTS) {
              onBookChanged(after: String): BookChanged
                @fusion__field(schema: EVENTS)
                @fusion__eventStream(
                  schema: EVENTS
                  topics: ["{{topic}}"]
                  broker: "memory"
                  message: "{ id title }"
                  cursorField: "cursor"
                  cursorArgument: "after"
                )
            }

            type BookChanged
              @fusion__type(schema: EVENTS) {
              id: Int!
                @fusion__field(schema: EVENTS)
              title: String!
                @fusion__field(schema: EVENTS)
              cursor: String
                @fusion__field(schema: EVENTS)
            }

            enum fusion__Schema {
              EVENTS
            }

            scalar fusion__FieldDefinition
            scalar fusion__FieldSelectionMap
            scalar fusion__FieldSelectionSet

            directive @fusion__type(
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION | ENUM | INPUT_OBJECT | SCALAR

            directive @fusion__field(
              schema: fusion__Schema!
              sourceName: String
              sourceType: String
              provides: fusion__FieldSelectionSet
              external: Boolean! = false
            ) repeatable on FIELD_DEFINITION

            directive @fusion__eventStream(
              schema: fusion__Schema!
              topics: [String!]
              broker: String
              message: fusion__FieldSelectionSet!
              cursorField: String
              cursorArgument: String
            ) on FIELD_DEFINITION
            """);

    private static ServiceCollection CreateRecordingServices(
        DocumentNode executionSchemaDocument,
        RecordingEventStreamBrokerHub hub)
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        services.AddSingleton<IEventStreamBrokerFactory, DefaultEventStreamBrokerFactory>();
        services.AddKeyedSingleton<IEventStreamBrokerProvider>(
            RecordingBrokerName,
            (_, _) => new RecordingEventStreamBrokerProvider(hub));

        var builder = services
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(executionSchemaDocument)
            .AddDiagnosticEventListener(_ => new RecordingDiagnosticEventListener(hub));

        builder.Services.AddSingleton<ISourceSchemaClientFactory>(
            new TestSourceSchemaClientFactory());

        FusionSetupUtilities.Configure(
            builder,
            setup => setup.ClientConfigurationModifiers.Add(
                _ => new TestSourceSchemaClientConfiguration("EVENTS")));

        return services;
    }

    private static DocumentNode CreateArgumentTopicExecutionSchemaDocument()
        => Utf8GraphQLParser.Parse(
            $$"""
            schema {
              query: Query
              subscription: Subscription
            }

            type Query
              @fusion__type(schema: EVENTS) {
              field: String
                @fusion__field(schema: EVENTS)
            }

            type Subscription
              @fusion__type(schema: EVENTS) {
              onBookChanged(bookId: String!): BookChanged
                @fusion__field(schema: EVENTS)
                @fusion__eventStream(
                  schema: EVENTS
                  topics: ["events.{$args.bookId}"]
                  broker: "{{RecordingBrokerName}}"
                  message: "{ id }"
                )
            }

            type BookChanged
              @fusion__type(schema: EVENTS) {
              id: Int!
                @fusion__field(schema: EVENTS)
            }

            enum fusion__Schema {
              EVENTS
            }

            scalar fusion__FieldDefinition
            scalar fusion__FieldSelectionMap
            scalar fusion__FieldSelectionSet

            directive @fusion__type(
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION | ENUM | INPUT_OBJECT | SCALAR

            directive @fusion__field(
              schema: fusion__Schema!
              sourceName: String
              sourceType: String
              provides: fusion__FieldSelectionSet
              external: Boolean! = false
            ) repeatable on FIELD_DEFINITION

            directive @fusion__eventStream(
              schema: fusion__Schema!
              topics: [String!]
              broker: String
              message: fusion__FieldSelectionSet!
              cursorField: String
              cursorArgument: String
            ) on FIELD_DEFINITION
            """);

    private static DocumentNode CreateRequiresCursorExecutionSchemaDocument(bool includeCursor)
    {
        var fieldArguments = includeCursor ? "(after: String)" : "";
        var cursorDirectiveArguments = includeCursor
            ? "cursorField: \"cursor\" cursorArgument: \"after\""
            : "";

        return Utf8GraphQLParser.Parse(
            $$"""
            schema {
              query: Query
              subscription: Subscription
            }

            type Query
              @fusion__type(schema: EVENTS) {
              field: String
                @fusion__field(schema: EVENTS)
            }

            type Subscription
              @fusion__type(schema: EVENTS) {
              onBookChanged{{fieldArguments}}: BookChanged
                @fusion__field(schema: EVENTS)
                @fusion__eventStream(
                  schema: EVENTS
                  topics: ["events"]
                  broker: "{{RecordingBrokerName}}"
                  message: "{ id }"
                  {{cursorDirectiveArguments}}
                )
            }

            type BookChanged
              @fusion__type(schema: EVENTS) {
              id: Int!
                @fusion__field(schema: EVENTS)
            }

            enum fusion__Schema {
              EVENTS
            }

            scalar fusion__FieldDefinition
            scalar fusion__FieldSelectionMap
            scalar fusion__FieldSelectionSet

            directive @fusion__type(
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION | ENUM | INPUT_OBJECT | SCALAR

            directive @fusion__field(
              schema: fusion__Schema!
              sourceName: String
              sourceType: String
              provides: fusion__FieldSelectionSet
              external: Boolean! = false
            ) repeatable on FIELD_DEFINITION

            directive @fusion__eventStream(
              schema: fusion__Schema!
              topics: [String!]
              broker: String
              message: fusion__FieldSelectionSet!
              cursorField: String
              cursorArgument: String
            ) on FIELD_DEFINITION
            """);
    }

    private static DocumentNode CreateUnresolvableTopicExecutionSchemaDocument()
        => Utf8GraphQLParser.Parse(
            $$"""
            schema {
              query: Query
              subscription: Subscription
            }

            type Query
              @fusion__type(schema: EVENTS) {
              field: String
                @fusion__field(schema: EVENTS)
            }

            type Subscription
              @fusion__type(schema: EVENTS) {
              onBookChanged: BookChanged
                @fusion__field(schema: EVENTS)
                @fusion__eventStream(
                  schema: EVENTS
                  topics: ["events.{$unknown}"]
                  broker: "{{RecordingBrokerName}}"
                  message: "{ id }"
                )
            }

            type BookChanged
              @fusion__type(schema: EVENTS) {
              id: Int!
                @fusion__field(schema: EVENTS)
            }

            enum fusion__Schema {
              EVENTS
            }

            scalar fusion__FieldDefinition
            scalar fusion__FieldSelectionMap
            scalar fusion__FieldSelectionSet

            directive @fusion__type(
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION | ENUM | INPUT_OBJECT | SCALAR

            directive @fusion__field(
              schema: fusion__Schema!
              sourceName: String
              sourceType: String
              provides: fusion__FieldSelectionSet
              external: Boolean! = false
            ) repeatable on FIELD_DEFINITION

            directive @fusion__eventStream(
              schema: fusion__Schema!
              topics: [String!]
              broker: String
              message: fusion__FieldSelectionSet!
              cursorField: String
              cursorArgument: String
            ) on FIELD_DEFINITION
            """);

    private sealed class RecordingDiagnosticEventListener(RecordingEventStreamBrokerHub hub)
        : FusionExecutionDiagnosticEventListener
    {
        public override void ExecutionNodeError(
            OperationPlanContext context,
            ExecutionNode node,
            Exception error)
            => hub.OnExecutionNodeError();

        public override void RequestError(RequestContext context, Exception error)
            => hub.OnRequestError(error);

        public override IDisposable ExecuteSubscription(
            RequestContext context,
            ulong subscriptionId)
        {
            hub.OnSubscriptionScopeStarted();
            return new SubscriptionScope(hub);
        }

        private sealed class SubscriptionScope(RecordingEventStreamBrokerHub hub) : IDisposable
        {
            public void Dispose()
            {
                hub.OnSubscriptionScopeEnded();

                if (hub.FailSubscriptionScopeDisposal)
                {
                    throw new InvalidOperationException(
                        "The subscription scope could not be ended.");
                }
            }
        }
    }

    private sealed class RecordingEventStreamBrokerHub
    {
        public int CreatedBrokers { get; private set; }

        public int DisposedBrokers { get; private set; }

        public int DisposedSubscriptions { get; private set; }

        public int EndedSubscriptionScopes { get; private set; }

        public bool FailBrokerDisposal { get; init; }

        public bool FailCancellationCallback { get; init; }

        public bool FailEventStreamDisposal { get; init; }

        public bool FailStartAsynchronously { get; init; }

        public bool FailStartWithGraphQLException { get; init; }

        public bool FailSubscriptionScopeDisposal { get; init; }

        public bool HoldStart { get; init; }

        public int ReportedExecutionNodeErrors { get; private set; }

        public Exception? RequestException { get; private set; }

        public bool RequiresCursor { get; private set; }

        public TaskCompletionSource StartHeld { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int StartedSubscriptionScopes { get; private set; }

        public void Capture(ISubscriptionFieldContext context)
            => RequiresCursor = context.RequiresCursor;

        public void OnBrokerCreated() => CreatedBrokers++;

        public void OnBrokerDisposed() => DisposedBrokers++;

        public void OnExecutionNodeError() => ReportedExecutionNodeErrors++;

        public void OnRequestError(Exception error) => RequestException = error;

        public void OnSubscriptionDisposed() => DisposedSubscriptions++;

        public void OnSubscriptionScopeEnded() => EndedSubscriptionScopes++;

        public void OnSubscriptionScopeStarted() => StartedSubscriptionScopes++;
    }

    private sealed class RecordingEventStreamBroker(RecordingEventStreamBrokerHub hub) : IEventStreamBroker
    {
        public async IAsyncEnumerable<EventMessage> SubscribeAsync(
            ISubscriptionFieldContext context,
            string[] topics,
            string? cursor,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await using var subscription = await StartSubscriptionAsync(
                context,
                topics,
                cursor,
                cancellationToken);

            await foreach (var message in subscription
                .ReadEventsAsync(cancellationToken)
                .WithCancellation(cancellationToken))
            {
                yield return message;
            }
        }

        public ValueTask<IEventStreamSubscription> StartSubscriptionAsync(
            ISubscriptionFieldContext context,
            string[] topics,
            string? cursor,
            CancellationToken cancellationToken)
        {
            hub.Capture(context);

            if (!string.IsNullOrEmpty(cursor))
            {
                throw new InvalidEventMessageCursorException();
            }

            if (hub.FailCancellationCallback)
            {
                cancellationToken.Register(
                    static () => throw new InvalidOperationException(
                        "The cancellation callback failed."));
            }

            if (hub.HoldStart)
            {
                return HoldStartAsync(cancellationToken);
            }

            if (hub.FailStartAsynchronously)
            {
                return FailStartAsync();
            }

            if (hub.FailStartWithGraphQLException)
            {
                throw new GraphQLException(
                    ErrorBuilder.New()
                        .SetMessage("The topic is not available.")
                        .SetCode("TOPIC_UNAVAILABLE")
                        .SetExtension("topic", "events")
                        .SetPath(Path.Root.Append("onBookChanged"))
                        .Build());
            }

            return new ValueTask<IEventStreamSubscription>(
                new RecordingEventStreamSubscription(hub));
        }

        private static async ValueTask<IEventStreamSubscription> FailStartAsync()
        {
            await Task.Yield();
            throw new InvalidOperationException("The subscription could not be started.");
        }

        private async ValueTask<IEventStreamSubscription> HoldStartAsync(
            CancellationToken cancellationToken)
        {
            hub.StartHeld.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new RecordingEventStreamSubscription(hub);
        }

        public ValueTask DisposeAsync()
        {
            hub.OnBrokerDisposed();

            if (hub.FailBrokerDisposal)
            {
                throw new InvalidOperationException("The broker could not be disposed.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailingDisposalEventStream(IAsyncEnumerable<EventMessage> eventStream)
        : IAsyncEnumerable<EventMessage>
    {
        public IAsyncEnumerator<EventMessage> GetAsyncEnumerator(
            CancellationToken cancellationToken = default)
            => new Enumerator(eventStream.GetAsyncEnumerator(cancellationToken));

        private sealed class Enumerator(IAsyncEnumerator<EventMessage> enumerator)
            : IAsyncEnumerator<EventMessage>
        {
            public EventMessage Current => enumerator.Current;

            public async ValueTask DisposeAsync()
            {
                await enumerator.DisposeAsync();
                throw new InvalidOperationException("The event stream could not be disposed.");
            }

            public ValueTask<bool> MoveNextAsync() => enumerator.MoveNextAsync();
        }
    }

    private sealed class RecordingEventStreamSubscription(RecordingEventStreamBrokerHub hub)
        : IEventStreamSubscription
    {
        public IAsyncEnumerable<EventMessage> ReadEventsAsync(CancellationToken cancellationToken)
            => hub.FailEventStreamDisposal
                ? new FailingDisposalEventStream(ReadCoreAsync())
                : ReadCoreAsync();

        private static async IAsyncEnumerable<EventMessage> ReadCoreAsync()
        {
            await Task.Yield();
            yield return CreateMessage("""{"id":1}"""u8, cursor: default);
        }

        public ValueTask DisposeAsync()
        {
            hub.OnSubscriptionDisposed();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingEventStreamBrokerProvider(RecordingEventStreamBrokerHub hub)
        : IEventStreamBrokerProvider
    {
        public IEventStreamBroker Create()
        {
            hub.OnBrokerCreated();
            return new RecordingEventStreamBroker(hub);
        }
    }

    private sealed class RefusingTopicValueValidator(string refusedValue)
        : IEventStreamTopicValueValidator
    {
        public bool IsValidTopicValue(string value)
            => !value.Equals(refusedValue, StringComparison.Ordinal);
    }

    private sealed class TestSourceSchemaClientFactory : ISourceSchemaClientFactory
    {
        public bool CanHandle(ISourceSchemaClientConfiguration configuration)
            => configuration is TestSourceSchemaClientConfiguration;

        public ISourceSchemaClient CreateClient(
            FusionSchemaDefinition schema,
            ISourceSchemaClientConfiguration configuration)
            => new ThrowingSourceSchemaClient();
    }

    private sealed class TestSourceSchemaClientConfiguration(string name)
        : ISourceSchemaClientConfiguration
    {
        public string Name { get; } = name;

        public SupportedOperationType SupportedOperations => SupportedOperationType.All;
    }

    private sealed class ThrowingSourceSchemaClient : ISourceSchemaClient
    {
        public SourceSchemaClientCapabilities Capabilities => SourceSchemaClientCapabilities.None;

        public async IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            throw new InvalidOperationException(
                $"The source schema '{request.SchemaName}' should not have been executed.");
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }

        public IAsyncEnumerable<SourceSchemaBatchResult> ExecuteBatchAsync(
            OperationPlanContext context,
            ImmutableArray<SourceSchemaClientRequest> requests,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync()
            => ValueTask.CompletedTask;
    }
}
