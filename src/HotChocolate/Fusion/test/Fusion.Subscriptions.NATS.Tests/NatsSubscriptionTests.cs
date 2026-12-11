using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using CookieCrumble.Resources;
using HotChocolate.Execution;
using HotChocolate.Fusion.Configuration;
using HotChocolate.Fusion.Execution;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;

namespace HotChocolate.Fusion.Subscriptions.NATS;

public sealed class NatsSubscriptionTests
{
    private readonly NatsResource _natsResource;

    public NatsSubscriptionTests(NatsResource natsResource)
    {
        _natsResource = natsResource;
    }

    [Fact]
    public async Task Subscribe_Should_DeliverEventWithCrossSchemaData_When_NatsBrokerPublishes()
    {
        // arrange
        var subject = "fusion." + Guid.NewGuid().ToString("N");
        var services = new ServiceCollection();
        services.AddHttpClient();
        services.AddNatsEventStreamBroker("nats", o =>
            o.Url = _natsResource.NatsConnectionString);

        var clients = new Dictionary<string, TestSourceSchemaClient>
        {
            ["EVENTS"] = new("""{"data":{}}""", failOnExecute: true),
            ["BOOKS"] = new(
                request =>
                    """{"data":{"{0}":{"id":1,"title":"Foo"}}}"""
                        .Replace("{0}", GetRootResponseName(request), StringComparison.Ordinal))
        };

        var builder = services
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(CreateExecutionSchemaDocument(subject));

        builder.Services.AddSingleton<ISourceSchemaClientFactory>(
            new TestSourceSchemaClientFactory(clients));

        FusionSetupUtilities.Configure(
            builder,
            setup =>
            {
                setup.ClientConfigurationModifiers.Add(
                    _ => new TestSourceSchemaClientConfiguration("EVENTS"));
                setup.ClientConfigurationModifiers.Add(
                    _ => new TestSourceSchemaClientConfiguration("BOOKS"));
            });

        var executor = await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var events = CollectOneEventAsync(
            executor,
            """
            subscription {
              onBookChanged {
                id
                title
              }
            }
            """,
            cts.Token);
        await Task.Delay(500, cts.Token);

        // act
        await using var pubConn = new NatsConnection(
            new NatsOpts { Url = _natsResource.NatsConnectionString });
        await pubConn.PublishAsync(subject, """{"id":1}"""u8.ToArray(), cancellationToken: cts.Token);

        // assert
        var results = await events;

        string.Join("\n---\n", results).MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Subscribe_Should_DeliverEvent_When_TopicTemplateEndsInWildcard()
    {
        // arrange
        var subject = "fusion." + Guid.NewGuid().ToString("N");
        var executor = await CreateGatewayAsync(subject + ".{$args.bookId}.>", broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var events = CollectOneEventAsync(
            executor,
            """
            subscription {
              onBookChanged(bookId: "1") {
                id
              }
            }
            """,
            cts.Token);
        await Task.Delay(500, cts.Token);

        // act
        await using var pubConn = new NatsConnection(
            new NatsOpts { Url = _natsResource.NatsConnectionString });
        await pubConn.PublishAsync(
            subject + ".1.created",
            """{"id":1}"""u8.ToArray(),
            cancellationToken: cts.Token);

        // assert
        var results = await events;
        Assert.Single(results).MatchInlineSnapshot(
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

    [Theory]
    [InlineData(null)]
    [InlineData("nats")]
    public async Task Subscribe_Should_Error_When_TopicArgumentValueIsWildcard(string? broker)
    {
        // arrange
        var subject = "fusion." + Guid.NewGuid().ToString("N");
        var executor = await CreateGatewayAsync(subject + ".{$args.bookId}", broker);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // act
        var request = OperationRequestBuilder.New()
            .SetDocument(
                """
                subscription {
                  onBookChanged(bookId: "*") {
                    id
                  }
                }
                """)
            .Build();
        await using var result = await executor.ExecuteAsync(request, cts.Token);

        // assert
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

    private static async Task<List<string>> CollectOneEventAsync(
        IRequestExecutor executor,
        string document,
        CancellationToken cancellationToken)
    {
        var request = OperationRequestBuilder.New()
            .SetDocument(document)
            .Build();

        var result = await executor.ExecuteAsync(request, cancellationToken);
        var stream = result.ExpectResponseStream();
        var events = new List<string>();

        await foreach (var operationResult in stream
            .ReadResultsAsync()
            .WithCancellation(cancellationToken))
        {
            events.Add(operationResult.ToJson());
            break;
        }

        await result.DisposeAsync();
        return events;
    }

    private static DocumentNode CreateArgumentTopicExecutionSchemaDocument(
        string topic,
        string? broker)
    {
        var brokerArgument = broker is null ? "" : $"broker: \"{broker}\"";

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
              onBookChanged(bookId: String!): Book
                @fusion__field(schema: EVENTS)
                @fusion__eventStream(
                  schema: EVENTS
                  topics: ["{{topic}}"]
                  {{brokerArgument}}
                  message: "{ id }"
                )
            }

            type Book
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
            ) on FIELD_DEFINITION
            """);
    }

    private static DocumentNode CreateExecutionSchemaDocument(string subject)
        => Utf8GraphQLParser.Parse(
            $$"""
            schema {
              query: Query
              subscription: Subscription
            }

            type Query
              @fusion__type(schema: BOOKS) {
              bookById(id: Int!): Book
                @fusion__field(schema: BOOKS)
            }

            type Subscription
              @fusion__type(schema: EVENTS) {
              onBookChanged: Book
                @fusion__field(schema: EVENTS)
                @fusion__eventStream(
                  schema: EVENTS
                  topics: ["{{subject}}"]
                  broker: "nats"
                  message: "{ id }"
                )
            }

            type Book
              @fusion__type(schema: EVENTS)
              @fusion__type(schema: BOOKS)
              @fusion__lookup(
                schema: BOOKS
                key: "{ id }"
                field: "bookById(id: Int!): Book"
                map: ["id"]
                internal: false
              ) {
              id: Int!
                @fusion__field(schema: EVENTS)
                @fusion__field(schema: BOOKS)
              title: String!
                @fusion__field(schema: BOOKS)
            }

            enum fusion__Schema {
              EVENTS
              BOOKS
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

            directive @fusion__lookup(
              schema: fusion__Schema!
              key: fusion__FieldSelectionSet!
              field: fusion__FieldDefinition!
              map: [fusion__FieldSelectionMap!]!
              internal: Boolean! = false
            ) repeatable on OBJECT | INTERFACE

            directive @fusion__eventStream(
              schema: fusion__Schema!
              topics: [String!]
              broker: String
              message: fusion__FieldSelectionSet!
            ) on FIELD_DEFINITION
            """);

    private async Task<IRequestExecutor> CreateGatewayAsync(string topic, string? broker)
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        services.AddNatsEventStreamBroker(broker, o =>
            o.Url = _natsResource.NatsConnectionString);

        var clients = new Dictionary<string, TestSourceSchemaClient>
        {
            ["EVENTS"] = new("""{"data":{}}""", failOnExecute: true)
        };

        var builder = services
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(CreateArgumentTopicExecutionSchemaDocument(topic, broker));

        builder.Services.AddSingleton<ISourceSchemaClientFactory>(
            new TestSourceSchemaClientFactory(clients));

        FusionSetupUtilities.Configure(
            builder,
            setup => setup.ClientConfigurationModifiers.Add(
                _ => new TestSourceSchemaClientConfiguration("EVENTS")));

        return await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
    }

    private static string GetRootResponseName(SourceSchemaClientRequest request)
    {
        var document = Utf8GraphQLParser.Parse(request.OperationSourceText.Value.Span);
        var operation = document.Definitions.OfType<OperationDefinitionNode>().Single();
        var field = operation.SelectionSet.Selections.OfType<FieldNode>().Single();

        return field.Alias?.Value ?? field.Name.Value;
    }

    private sealed class TestSourceSchemaClient : ISourceSchemaClient
    {
        private readonly Func<SourceSchemaClientRequest, string> _createResponse;
        private readonly bool _failOnExecute;
        private readonly List<SourceSchemaClientRequest> _requests = [];

        public TestSourceSchemaClient(string response, bool failOnExecute = false)
            : this(_ => response, failOnExecute)
        {
        }

        public TestSourceSchemaClient(
            Func<SourceSchemaClientRequest, string> createResponse,
            bool failOnExecute = false)
        {
            _createResponse = createResponse;
            _failOnExecute = failOnExecute;
        }

        public IReadOnlyList<SourceSchemaClientRequest> Requests => _requests;

        public SourceSchemaClientCapabilities Capabilities => SourceSchemaClientCapabilities.None;

        public async IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (_failOnExecute)
            {
                throw new InvalidOperationException(
                    $"The source schema '{request.SchemaName}' should not have been executed.");
            }

            _requests.Add(request);

            var response = Encoding.UTF8.GetBytes(_createResponse(request));
            var arena = context.MemorySource.GetNextArena();
            var document = SourceResultDocument.Parse(arena, response, response.Length);

            var variable = request.Variables.IsDefaultOrEmpty
                ? VariableValues.Empty
                : request.Variables[0];

            yield return variable.AdditionalPaths.IsDefaultOrEmpty
                ? new SourceSchemaResult(variable.Path, document)
                : new SourceSchemaResult(variable.Path, document, additionalPaths: variable.AdditionalPaths);

            await Task.Yield();
        }

        public IAsyncEnumerable<SourceSchemaBatchResult> ExecuteBatchAsync(
            OperationPlanContext context,
            ImmutableArray<SourceSchemaClientRequest> requests,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask<ISourceSchemaSubscription> StartSubscriptionAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync()
            => ValueTask.CompletedTask;
    }

    private sealed class TestSourceSchemaClientFactory(
        IReadOnlyDictionary<string, TestSourceSchemaClient> clients)
        : ISourceSchemaClientFactory
    {
        public bool CanHandle(ISourceSchemaClientConfiguration configuration)
            => configuration is TestSourceSchemaClientConfiguration;

        public ISourceSchemaClient CreateClient(
            FusionSchemaDefinition schema,
            ISourceSchemaClientConfiguration configuration)
            => clients[configuration.Name];
    }

    private sealed class TestSourceSchemaClientConfiguration(string name)
        : ISourceSchemaClientConfiguration
    {
        public string Name { get; } = name;

        public SupportedOperationType SupportedOperations => SupportedOperationType.All;
    }
}
