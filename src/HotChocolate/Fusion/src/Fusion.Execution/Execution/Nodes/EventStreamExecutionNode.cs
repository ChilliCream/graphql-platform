using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Reactive.Disposables;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Diagnostics;
using HotChocolate.Fusion.Subscriptions;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Execution.Nodes;

public sealed class EventStreamExecutionNode : ExecutionNode
{
    private static readonly JsonWriterOptions s_eventMessageWriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly EventStreamSource _eventStreamSource;
    private readonly string _message;
    private readonly ResultSelectionSet _resultSelectionSet;
    private readonly ExecutionNodeCondition[] _conditions;
    private readonly SelectionPath _source;
    private readonly SelectionPath _target;

    internal EventStreamExecutionNode(
        int id,
        string fieldName,
        SelectionPath target,
        SelectionPath source,
        ResultSelectionSet resultSelectionSet,
        EventStreamSource eventStreamSource,
        string message,
        ExecutionNodeCondition[] conditions)
    {
        ArgumentException.ThrowIfNullOrEmpty(fieldName);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(resultSelectionSet);
        ArgumentNullException.ThrowIfNull(eventStreamSource);
        ArgumentException.ThrowIfNullOrEmpty(message);
        ArgumentNullException.ThrowIfNull(conditions);

        Id = id;
        FieldName = fieldName;
        _target = target;
        _source = source;
        _resultSelectionSet = resultSelectionSet;
        _eventStreamSource = eventStreamSource;
        _message = message;
        _conditions = conditions;
    }

    public override int Id { get; }

    public override ExecutionNodeType Type => ExecutionNodeType.EventStream;

    public override ReadOnlySpan<ExecutionNodeCondition> Conditions => _conditions;

    public override string? SchemaName => null;

    public string FieldName { get; }

    public SelectionPath Target => _target;

    public SelectionPath Source => _source;

    internal ResultSelectionSet ResultSelectionSet => _resultSelectionSet;

    internal EventStreamSource EventStreamSource => _eventStreamSource;

    internal string Message => _message;

    protected override ValueTask<ExecutionStatus> OnExecuteAsync(
        OperationPlanContext context,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException(
            "Event stream execution nodes are started by the subscription executor.");

    internal async ValueTask<SubscriptionResult> SubscribeAsync(
        OperationPlanContext context,
        CancellationToken cancellationToken)
    {
        var subscriptionId = SubscriptionId.Next();
        var subscription = new BrokerSubscription(
            _eventStreamSource,
            context.DiagnosticEvents.ExecuteSubscription(context.RequestContext, subscriptionId),
            cancellationToken);

        try
        {
            await StartAsync(context, subscription).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                context.DiagnosticEvents.ExecutionNodeError(context, this, exception);
            }

            try
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception disposalException)
            {
                context.DiagnosticEvents.RequestError(context.RequestContext, disposalException);
            }

            // A cancelled request ends the start as cancelled, whatever the start threw.
            cancellationToken.ThrowIfCancellationRequested();

            return SubscriptionResult.Failed(subscriptionId, CreateStartErrors(exception));
        }

        var stream = new EventStreamSubscriptionEnumerable(
            context,
            this,
            subscriptionId,
            subscription,
            context.DiagnosticEvents);

        return SubscriptionResult.Success(subscriptionId, stream, subscription);
    }

    private ValueTask StartAsync(OperationPlanContext context, BrokerSubscription subscription)
    {
        var source = _eventStreamSource;
        var subscriptionContext = new SubscriptionFieldContext(
            context,
            FieldName,
            requiresCursor: !string.IsNullOrEmpty(source.CursorField));
        var cursor = ResolveCursor(source.CursorArgument, subscriptionContext);
        var topicValueValidator = context.RequestContext.RequestServices
            .GetKeyedService<IEventStreamTopicValueValidator>(
                source.Broker ?? DefaultEventStreamBrokerFactory.DefaultBrokerKey);
        var topics = ResolveTopics(source.Topics, context, this, topicValueValidator);
        var broker = context.RequestContext.RequestServices
            .GetRequiredService<IEventStreamBrokerFactory>()
            .Create(source.Broker);

        return subscription.StartAsync(broker, subscriptionContext, topics, cursor);
    }

    private static IReadOnlyList<IError> CreateStartErrors(Exception exception)
        => exception switch
        {
            GraphQLException { Errors.Count: > 0 } graphQLException => graphQLException.Errors,
            InvalidEventMessageCursorException cursorException
                => [ErrorHelper.InvalidEventMessageCursor(cursorException)],
            InvalidEventStreamTopicValueException topicValueException
                => [ErrorHelper.InvalidEventStreamTopicValue(topicValueException)],
            _ => [ErrorHelper.SubscriptionStartError(exception)]
        };

    private static string[] ResolveTopics(
        ImmutableArray<string> topics,
        OperationPlanContext context,
        EventStreamExecutionNode node,
        IEventStreamTopicValueValidator? topicValueValidator)
    {
        if (topics.IsDefaultOrEmpty)
        {
            return [node.FieldName];
        }

        var resolvedTopics = new string[topics.Length];

        for (var i = 0; i < topics.Length; i++)
        {
            resolvedTopics[i] = ResolveTopic(topics[i], context, node, topicValueValidator);
        }

        return resolvedTopics;
    }

    private static string ResolveTopic(
        string topic,
        OperationPlanContext context,
        EventStreamExecutionNode node,
        IEventStreamTopicValueValidator? topicValueValidator)
        => TopicTemplate.Expand(
            topic,
            expression => ResolveTopicExpression(
                expression,
                context,
                node,
                topicValueValidator));

    private static string ResolveTopicExpression(
        ReadOnlySpan<char> expression,
        OperationPlanContext context,
        EventStreamExecutionNode node,
        IEventStreamTopicValueValidator? topicValueValidator)
    {
        if (expression.SequenceEqual("context.path"))
        {
            return ResolveContextPath(node);
        }

        const string argsPrefix = "args.";

        if (expression.StartsWith(argsPrefix, StringComparison.Ordinal))
        {
            return ResolveArgument(
                expression[argsPrefix.Length..].ToString(),
                context,
                node,
                topicValueValidator);
        }

        throw new InvalidOperationException(
            $"The event stream topic expression '{{${expression.ToString()}}}' is not supported.");
    }

    private static string ResolveArgument(
        string argumentName,
        OperationPlanContext context,
        EventStreamExecutionNode node,
        IEventStreamTopicValueValidator? topicValueValidator)
    {
        var rootField = GetRootField(context.OperationPlan.Operation.Definition, node.FieldName);

        foreach (var argument in rootField.Arguments)
        {
            if (argument.Name.Value.Equals(argumentName, StringComparison.Ordinal))
            {
                var value = argument.Value is VariableNode variable
                    ? context.Variables.GetValue<IValueNode>(variable.Name.Value)
                    : argument.Value;
                var topicValue = FormatTopicValue(value);

                if (topicValueValidator?.IsValidTopicValue(topicValue) == false)
                {
                    throw ThrowHelper.InvalidEventStreamTopicValue(argumentName);
                }

                return topicValue;
            }
        }

        throw new InvalidOperationException(
            $"The event stream topic references an unknown argument '{argumentName}'.");
    }

    private static FieldNode GetRootField(
        OperationDefinitionNode definition,
        string responseName)
    {
        foreach (var selection in definition.SelectionSet.Selections)
        {
            if (selection is FieldNode field
                && !field.Name.Value.Equals(
                    IntrospectionFieldNames.TypeName,
                    StringComparison.Ordinal)
                && (field.Alias?.Value ?? field.Name.Value).Equals(
                    responseName,
                    StringComparison.Ordinal))
            {
                return field;
            }
        }

        throw new InvalidOperationException(
            $"The event stream root field '{responseName}' was not found.");
    }

    private static string ResolveContextPath(EventStreamExecutionNode node)
    {
        var builder = new StringBuilder();
        var lastField = default(string);

        for (var i = 0; i < node._target.Length; i++)
        {
            var segment = node._target[i];
            if (segment.Kind is not SelectionPathSegmentKind.Field)
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append('.');
            }

            builder.Append(segment.Name);
            lastField = segment.Name;
        }

        if (!string.Equals(lastField, node.FieldName, StringComparison.Ordinal))
        {
            if (builder.Length > 0)
            {
                builder.Append('.');
            }

            builder.Append(node.FieldName);
        }

        return builder.ToString();
    }

    private static string FormatTopicValue(IValueNode value)
        => value switch
        {
            StringValueNode stringValue => stringValue.Value,
            EnumValueNode enumValue => enumValue.Value,
            IntValueNode intValue => intValue.Value,
            FloatValueNode floatValue => floatValue.Value,
            BooleanValueNode booleanValue => booleanValue.Value ? "true" : "false",
            NullValueNode => "null",
            _ => value.ToString(indented: false)
        };

    private static string? ResolveCursor(
        string? cursorArgument,
        SubscriptionFieldContext subscriptionContext)
    {
        if (string.IsNullOrEmpty(cursorArgument)
            || !subscriptionContext.Arguments.TryGetValue(cursorArgument, out var value)
            || value is NullValueNode)
        {
            return null;
        }

        Debug.Assert(
            value is StringValueNode,
            "The event stream cursor argument is guaranteed to be a string by GraphQL validation.");
        return ((StringValueNode)value).Value;
    }

    private static void ThrowIfDisposalFailed(List<Exception>? exceptions)
    {
        if (exceptions is null)
        {
            return;
        }

        if (exceptions.Count == 1)
        {
            ExceptionDispatchInfo.Throw(exceptions[0]);
        }

        throw ThrowHelper.EventStreamSubscriptionDisposalFailed(exceptions);
    }

    private sealed class EventStreamSubscriptionEnumerable(
        OperationPlanContext context,
        EventStreamExecutionNode node,
        ulong subscriptionId,
        BrokerSubscription subscription,
        IFusionExecutionDiagnosticEvents diagnosticEvents)
        : IAsyncEnumerable<EventMessageResult>
    {
        private readonly OperationPlanContext _context = context;
        private readonly EventStreamExecutionNode _node = node;
        private readonly ulong _subscriptionId = subscriptionId;
        private readonly BrokerSubscription _subscription = subscription;
        private readonly IFusionExecutionDiagnosticEvents _diagnosticEvents = diagnosticEvents;

        public IAsyncEnumerator<EventMessageResult> GetAsyncEnumerator(
            CancellationToken cancellationToken = default)
            => new EventStreamSubscriptionEnumerator(
                _context,
                _node,
                _subscriptionId,
                _subscription,
                _diagnosticEvents,
                cancellationToken);
    }

    private sealed class EventStreamSubscriptionEnumerator : IAsyncEnumerator<EventMessageResult>
    {
        private readonly OperationPlanContext _context;
        private readonly EventStreamExecutionNode _node;
        private readonly ulong _subscriptionId;
        private readonly BrokerSubscription _subscription;
        private readonly IAsyncEnumerator<EventMessage> _events;
        private readonly IFusionExecutionDiagnosticEvents _diagnosticEvents;
        private readonly CancellationToken _cancellationToken;
        private readonly SourceSchemaResult[] _resultBuffer = new SourceSchemaResult[1];
        private bool _completed;
        private bool _disposed;

        public EventStreamSubscriptionEnumerator(
            OperationPlanContext context,
            EventStreamExecutionNode node,
            ulong subscriptionId,
            BrokerSubscription subscription,
            IFusionExecutionDiagnosticEvents diagnosticEvents,
            CancellationToken cancellationToken)
        {
            _context = context;
            _node = node;
            _subscriptionId = subscriptionId;
            _subscription = subscription;
            _diagnosticEvents = diagnosticEvents;
            _cancellationToken = cancellationToken;
            _events = subscription.ReadEvents(cancellationToken);
        }

        public EventMessageResult Current { get; private set; } = null!;

        public async ValueTask<bool> MoveNextAsync()
        {
            if (_disposed || _completed || _cancellationToken.IsCancellationRequested)
            {
                Current = null!;
                return false;
            }

            var subscription = _subscription;
            bool hasResult;

            try
            {
                hasResult = await _events.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _completed = true;

                // A cancellation signalled while the broker read was in flight (client
                // abort, shutdown, or disposal of the subscription) ends the stream like a
                // cancellation observed before the read.
                if (exception is OperationCanceledException
                    && (_cancellationToken.IsCancellationRequested
                        || subscription.IsCancellationRequested))
                {
                    Current = null!;
                    return false;
                }

                _diagnosticEvents.SubscriptionEventError(
                    _context,
                    _node,
                    subscription.Source.SchemaName,
                    _subscriptionId,
                    exception);

                // A failed broker read ends the stream with a single terminal error result,
                // mirroring how the operation subscription node terminates on a failed
                // transport read. The error result is built on its own event arena, like
                // every delivered event, so the arena travels with that result. No per-event
                // scope is open at read stage.
                _context.SetActiveEventArena(subscription.ArenaSource.GetNextArena());
                _context.AddErrors(
                    ErrorBuilder.FromException(exception).Build(),
                    _node._resultSelectionSet,
                    Path.Root);

                var timestamp = Stopwatch.GetTimestamp();
                Current = new EventMessageResult(
                    _node.Id,
                    Activity.Current,
                    ExecutionStatus.Failed,
                    Disposable.Empty,
                    timestamp,
                    Stopwatch.GetTimestamp(),
                    Exception: exception,
                    VariableValueSets: [],
                    DependentsToExecute: default);
                return true;
            }

            if (!hasResult)
            {
                Current = null!;
                return false;
            }

            Current = ProcessEvent(subscription, _events.Current);
            return true;
        }

        public ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            return _subscription.DisposeAsync();
        }

        /// <summary>
        /// Decodes one broker message into an event result. A message that cannot be decoded produces
        /// one error result for that event and the subscription stays open for the following messages.
        /// </summary>
        private EventMessageResult ProcessEvent(BrokerSubscription subscription, EventMessage message)
        {
            SourceSchemaResult? sourceResult = null;
            IDisposable? scope = null;
            var arenaBefore = subscription.ArenaSource.Arena;
            var arenaBound = false;
            var start = Stopwatch.GetTimestamp();

            try
            {
                scope = _diagnosticEvents.ExecuteSubscriptionNode(
                    _context,
                    _node,
                    subscription.Source.SchemaName,
                    _subscriptionId);

                using (message)
                {
                    var arena = subscription.ArenaSource.GetNextArena();
                    var document = DecodeMessage(
                        arena,
                        message,
                        _node.FieldName,
                        _node._eventStreamSource.CursorField);
                    sourceResult = new SourceSchemaResult(CompactPath.Root, document);
                    _resultBuffer[0] = sourceResult;

                    _context.SetActiveEventArena(subscription.ArenaSource.Arena);
                    arenaBound = true;
                    _context.AddPartialResults(
                        _node._source,
                        _resultBuffer,
                        _node._resultSelectionSet,
                        containsErrors: true);

                    sourceResult = null;
                }

                return new EventMessageResult(
                    _node.Id,
                    Activity.Current,
                    ExecutionStatus.Success,
                    scope,
                    start,
                    Stopwatch.GetTimestamp(),
                    Exception: null,
                    VariableValueSets: [],
                    DependentsToExecute: default);
            }
            catch (Exception exception)
            {
                message.Dispose();
                sourceResult?.Dispose();

                // The arena minted for this event is owned by this enumerator until it is bound as the
                // active event arena. The error result is built on its own event arena: a minted but
                // unbound arena is released and replaced by a fresh one; a bound arena stays active.
                if (!arenaBound)
                {
                    var arena = subscription.ArenaSource.Arena;

                    if (!ReferenceEquals(arena, arenaBefore))
                    {
                        ((IDisposable)arena).Dispose();
                    }

                    _context.SetActiveEventArena(subscription.ArenaSource.GetNextArena());
                }

                scope ??= Disposable.Empty;

                _context.DiagnosticEvents.SubscriptionEventError(
                    _context,
                    _node,
                    subscription.Source.SchemaName,
                    _subscriptionId,
                    exception);
                _context.AddErrors(
                    ErrorBuilder.FromException(exception).Build(),
                    _node._resultSelectionSet,
                    Path.Root);

                return new EventMessageResult(
                    _node.Id,
                    Activity.Current,
                    ExecutionStatus.Failed,
                    scope,
                    start,
                    Stopwatch.GetTimestamp(),
                    Exception: exception,
                    VariableValueSets: [],
                    DependentsToExecute: default);
            }
        }

        private static SourceResultDocument DecodeMessage(
            IMemoryArena arena,
            EventMessage message,
            string fieldName,
            string? cursorField)
        {
            using var buffer = new ArenaBufferWriter(arena);
            var writer = new JsonWriter(buffer, s_eventMessageWriterOptions);

            writer.WriteStartObject();
            writer.WritePropertyName("data"u8);
            writer.WriteStartObject();
            writer.WritePropertyName(fieldName);
            WriteEventPayload(writer, message, cursorField);
            writer.WriteEndObject();
            writer.WriteEndObject();

            return SourceResultDocument.ParseFilled(
                arena,
                buffer.Segments,
                buffer.UsedChunks,
                buffer.LastLength);
        }

        private static void WriteEventPayload(
            JsonWriter writer,
            EventMessage message,
            string? cursorField)
        {
            if (string.IsNullOrEmpty(cursorField))
            {
                writer.WriteRawValue(message.Body);
                return;
            }

            var reader = new Utf8JsonReader(message.Body, isFinalBlock: true, state: default);
            using var document = JsonDocument.ParseValue(ref reader);

            if (document.RootElement.ValueKind is not JsonValueKind.Object)
            {
                throw new InvalidOperationException(
                    "The event stream message body must be a JSON object when a cursor field is configured.");
            }

            writer.WriteStartObject();

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.NameEquals(cursorField))
                {
                    continue;
                }

                writer.WritePropertyName(property.Name);
                WriteRawJsonValue(writer, property.Value);
            }

            writer.WritePropertyName(cursorField);

            if (message.Cursor.IsEmpty)
            {
                writer.WriteNullValue();
            }
            else
            {
                WriteCursorValue(writer, message.Cursor);
            }

            writer.WriteEndObject();
        }

        private static void WriteCursorValue(JsonWriter writer, ReadOnlySpan<byte> cursor)
        {
            var byteCount = cursor.Length + 2;
            byte[]? rented = null;
            var buffer = byteCount <= 256
                ? stackalloc byte[byteCount]
                : rented = ArrayPool<byte>.Shared.Rent(byteCount);

            try
            {
                buffer[0] = (byte)'"';
                cursor.CopyTo(buffer[1..]);
                buffer[byteCount - 1] = (byte)'"';
                writer.WriteRawValue(buffer[..byteCount]);
            }
            finally
            {
                if (rented is not null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }

        private static void WriteRawJsonValue(JsonWriter writer, JsonElement element)
        {
            var rawText = element.GetRawText();
            var byteCount = Encoding.UTF8.GetByteCount(rawText);
            byte[]? rented = null;
            var buffer = byteCount <= 256
                ? stackalloc byte[byteCount]
                : rented = ArrayPool<byte>.Shared.Rent(byteCount);

            try
            {
                var written = Encoding.UTF8.GetBytes(rawText, buffer);
                writer.WriteRawValue(buffer[..written]);
            }
            finally
            {
                if (rented is not null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }
    }

    /// <summary>
    /// A broker subscription together with the broker, the diagnostic scope, and the cancellation
    /// source it was started with. Disposing it releases all of them, once.
    /// </summary>
    private sealed class BrokerSubscription(
        EventStreamSource source,
        IDisposable scope,
        CancellationToken cancellationToken)
        : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        private IEventStreamBroker? _broker;
        private IEventStreamSubscription? _subscription;
        private IAsyncEnumerator<EventMessage>? _events;
        private int _disposed;

        public EventStreamSource Source { get; } = source;

        public SubscriptionArenaSource ArenaSource { get; } = new();

        public bool IsCancellationRequested => _cts.IsCancellationRequested;

        public async ValueTask StartAsync(
            IEventStreamBroker broker,
            ISubscriptionFieldContext context,
            string[] topics,
            string? cursor)
        {
            _broker = broker;
            _subscription = await broker
                .StartSubscriptionAsync(context, topics, cursor, _cts.Token)
                .ConfigureAwait(false);
        }

        public IAsyncEnumerator<EventMessage> ReadEvents(CancellationToken cancellationToken)
        {
            _events = _subscription!
                .ReadEventsAsync(cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            return _events;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            List<Exception>? exceptions = null;

            try
            {
                await _cts.CancelAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                (exceptions ??= []).Add(exception);
            }

            try
            {
                if (_events is not null)
                {
                    await _events.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                (exceptions ??= []).Add(exception);
            }

            try
            {
                if (_subscription is not null)
                {
                    await _subscription.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                (exceptions ??= []).Add(exception);
            }

            try
            {
                if (_broker is not null)
                {
                    await _broker.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                (exceptions ??= []).Add(exception);
            }

            try
            {
                scope.Dispose();
            }
            catch (Exception exception)
            {
                (exceptions ??= []).Add(exception);
            }

            _cts.Dispose();
            ThrowIfDisposalFailed(exceptions);
        }
    }
}
