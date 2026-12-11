using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Amazon;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;

namespace HotChocolate.Fusion.Subscriptions.AmazonSqs;

internal sealed class AmazonSqsEventStreamBroker(
    AmazonSqsEventStreamOptions options,
    TimeProvider timeProvider) : IEventStreamBroker
{
    private const string QueueArnAttribute = "QueueArn";
    private const string QueuePolicyAttribute = "Policy";
    private const string VisibilityTimeoutAttribute = "VisibilityTimeout";
    private const string MessageRetentionPeriodAttribute = "MessageRetentionPeriod";
    private const string RawMessageDeliveryAttribute = "RawMessageDelivery";

    private readonly IAmazonSQS _client = CreateQueueClient(options);
    private readonly IAmazonSimpleNotificationService? _notificationClient =
        options.ResolveTopicArn is null ? null : CreateNotificationClient(options);
    private readonly List<SubscriptionSession> _sessions = [];
    private TaskCompletionSource? _clientCallsEnded;
    private int _clientCalls;
    private bool _clientsClosed;
    private bool _disposed;

    public IAsyncEnumerable<EventMessage> SubscribeAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken cancellationToken)
    {
        ValidateRequest(context, topics, cursor);

        return ReadSubscriptionAsync(topics, cancellationToken);
    }

    public ValueTask<IEventStreamSubscription> StartSubscriptionAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken cancellationToken)
    {
        ValidateRequest(context, topics, cursor);

        return StartAsync(topics, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        SubscriptionSession[] sessions;

        lock (_sessions)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            sessions = [.. _sessions];
            _sessions.Clear();
        }

        for (var i = 0; i < sessions.Length; i++)
        {
            sessions[i].Cancel();
        }

        for (var i = 0; i < sessions.Length; i++)
        {
            using var teardown = CreateTeardownCancellation();
            await DeleteResourcesAsync(sessions[i], teardown.Token).ConfigureAwait(false);
        }

        await CloseClientsAsync().ConfigureAwait(false);

        if (_client is IDisposable disposable)
        {
            disposable.Dispose();
        }

        if (_notificationClient is IDisposable notificationDisposable)
        {
            notificationDisposable.Dispose();
        }
    }

    private async IAsyncEnumerable<EventMessage> ReadSubscriptionAsync(
        string[] topics,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var subscription = await StartAsync(topics, cancellationToken)
            .ConfigureAwait(false);

        await foreach (var message in subscription
            .ReadEventsAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            yield return message;
        }
    }

    private async ValueTask<IEventStreamSubscription> StartAsync(
        string[] topics,
        CancellationToken cancellationToken)
    {
        var subscription = new SqsSubscription(
            this,
            CreateSession(cancellationToken),
            topics,
            options.CreateMessageChannel);

        try
        {
            await subscription.StartAsync().ConfigureAwait(false);

            return subscription;
        }
        catch
        {
            try
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // The start failure is the error to report, not a failure of its teardown.
            }

            throw;
        }
    }

    private void ValidateRequest(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentOutOfRangeException.ThrowIfZero(topics.Length);

        for (var i = 0; i < topics.Length; i++)
        {
            ArgumentException.ThrowIfNullOrEmpty(topics[i]);
        }

        if (!string.IsNullOrEmpty(cursor))
        {
            throw new InvalidEventMessageCursorException();
        }
    }

    private async IAsyncEnumerable<EventMessage> ReadQueueAsync(
        string queueUrl,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            ReceiveMessageResponse response;

            try
            {
                using var clientCall = BeginClientCall();
                response = await _client.ReceiveMessageAsync(
                    CreateReceiveRequest(queueUrl),
                    cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested
                && ex is ObjectDisposedException or AmazonSQSException)
            {
                break;
            }

            if (response.Messages is not { Count: > 0 } messages)
            {
                continue;
            }

            for (var i = 0; i < messages.Count; i++)
            {
                var message = messages[i];
                var eventMessage = CreateMessage(message);

                try
                {
                    yield return eventMessage;
                }
                finally
                {
                    await DeleteMessageAsync(queueUrl, message, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
    }

    private SubscriptionSession CreateSession(CancellationToken cancellationToken)
    {
        var session = new SubscriptionSession(cancellationToken);

        lock (_sessions)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _sessions.Add(session);
        }

        return session;
    }

    private void RemoveSession(SubscriptionSession session)
    {
        lock (_sessions)
        {
            _sessions.Remove(session);
        }
    }

    /// <summary>
    /// Registers a call to one of the clients. The clients are disposed only after the call has ended.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The broker has closed its clients.</exception>
    private ClientCall BeginClientCall()
    {
        lock (_sessions)
        {
            ObjectDisposedException.ThrowIf(_clientsClosed, this);
            _clientCalls++;
        }

        return new ClientCall(this);
    }

    private void EndClientCall()
    {
        TaskCompletionSource? ended;

        lock (_sessions)
        {
            ended = --_clientCalls == 0 ? _clientCallsEnded : null;
        }

        ended?.TrySetResult();
    }

    /// <summary>
    /// Rejects further calls to the clients and completes when the calls in flight have ended.
    /// </summary>
    private Task CloseClientsAsync()
    {
        lock (_sessions)
        {
            _clientsClosed = true;

            if (_clientCalls == 0)
            {
                return Task.CompletedTask;
            }

            _clientCallsEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _clientCallsEnded.Task;
        }
    }

    private async Task<string> CreateQueueAsync(
        string topic,
        SubscriptionSession session,
        CancellationToken cancellationToken)
    {
        var queueName = CreateQueueName(topic, options.QueueNamePrefix);
        session.AddQueueName(queueName);

        CreateQueueResponse response;

        using (BeginClientCall())
        {
            response = await _client.CreateQueueAsync(
                new CreateQueueRequest
                {
                    QueueName = queueName,
                    Attributes = new Dictionary<string, string>
                    {
                        [VisibilityTimeoutAttribute] =
                            options.VisibilityTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
                        [MessageRetentionPeriodAttribute] = "3600"
                    }
                },
                cancellationToken)
                .ConfigureAwait(false);
        }

        session.SetQueueUrl(queueName, response.QueueUrl);

        await SubscribeQueueToTopicAsync(topic, response.QueueUrl, session, cancellationToken)
            .ConfigureAwait(false);

        options.OnQueueReady?.Invoke(response.QueueUrl);

        return response.QueueUrl;
    }

    private async Task SubscribeQueueToTopicAsync(
        string topic,
        string queueUrl,
        SubscriptionSession session,
        CancellationToken cancellationToken)
    {
        if (options.ResolveTopicArn is not { } resolveTopicArn)
        {
            return;
        }

        var topicArn = resolveTopicArn(topic);

        if (string.IsNullOrWhiteSpace(topicArn))
        {
            throw new InvalidOperationException(
                "Amazon SQS SNS fan-out requires the topic ARN resolver to return a topic ARN.");
        }

        var queueArn = await GetQueueArnAsync(queueUrl, cancellationToken).ConfigureAwait(false);

        await SetQueuePolicyAsync(queueUrl, queueArn, topicArn, cancellationToken)
            .ConfigureAwait(false);

        var subscription = session.AddSubscription(topicArn, queueArn);

        using var clientCall = BeginClientCall();
        var response = await _notificationClient!.SubscribeAsync(
            new SubscribeRequest
            {
                TopicArn = topicArn,
                Protocol = "sqs",
                Endpoint = queueArn,
                Attributes = new Dictionary<string, string>
                {
                    [RawMessageDeliveryAttribute] = "true"
                }
            },
            cancellationToken)
            .ConfigureAwait(false);

        subscription.Arn = response.SubscriptionArn;
    }

    private async Task<string> GetQueueArnAsync(
        string queueUrl,
        CancellationToken cancellationToken)
    {
        using var clientCall = BeginClientCall();
        var response = await _client.GetQueueAttributesAsync(
            new GetQueueAttributesRequest
            {
                QueueUrl = queueUrl,
                AttributeNames = [QueueArnAttribute]
            },
            cancellationToken)
            .ConfigureAwait(false);

        if (!response.Attributes.TryGetValue(QueueArnAttribute, out var queueArn)
            || string.IsNullOrWhiteSpace(queueArn))
        {
            throw new InvalidOperationException(
                "The Amazon SQS queue ARN could not be resolved.");
        }

        return queueArn;
    }

    private async Task SetQueuePolicyAsync(
        string queueUrl,
        string queueArn,
        string topicArn,
        CancellationToken cancellationToken)
    {
        using var clientCall = BeginClientCall();
        await _client.SetQueueAttributesAsync(
            new SetQueueAttributesRequest
            {
                QueueUrl = queueUrl,
                Attributes = new Dictionary<string, string>
                {
                    [QueuePolicyAttribute] = CreateSnsQueuePolicy(queueArn, topicArn)
                }
            },
            cancellationToken)
            .ConfigureAwait(false);
    }

    private ReceiveMessageRequest CreateReceiveRequest(string queueUrl)
        => new()
        {
            QueueUrl = queueUrl,
            MaxNumberOfMessages = options.MaxNumberOfMessages,
            WaitTimeSeconds = options.WaitTimeSeconds,
            VisibilityTimeout = options.VisibilityTimeoutSeconds,
            MessageAttributeNames = ["All"]
        };

    private async Task PumpMessagesAsync(
        string queueUrl,
        ChannelWriter<EventMessage> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ReceiveMessageResponse response;

                using (BeginClientCall())
                {
                    response = await _client.ReceiveMessageAsync(
                        CreateReceiveRequest(queueUrl),
                        cancellationToken)
                        .ConfigureAwait(false);
                }

                if (response.Messages is not { Count: > 0 } messages)
                {
                    continue;
                }

                var accepted = new List<Message>(messages.Count);

                for (var i = 0; i < messages.Count; i++)
                {
                    var eventMessage = CreateMessage(messages[i]);

                    if (!await WriteMessageAsync(writer, eventMessage, cancellationToken)
                        .ConfigureAwait(false))
                    {
                        break;
                    }

                    accepted.Add(messages[i]);
                }

                if (accepted.Count > 0)
                {
                    await DeleteMessagesAsync(queueUrl, accepted, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ChannelClosedException)
        {
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested
            && ex is ObjectDisposedException or AmazonSQSException)
        {
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex);
        }
    }

    private async Task DeleteMessageAsync(
        string queueUrl,
        Message message,
        CancellationToken cancellationToken)
    {
        try
        {
            await DeleteMessagesAsync(queueUrl, [message], CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested
            && ex is ObjectDisposedException or AmazonSQSException)
        {
        }
    }

    private async Task DeleteMessagesAsync(
        string queueUrl,
        IReadOnlyList<Message> messages,
        CancellationToken cancellationToken)
    {
        var entries = new List<DeleteMessageBatchRequestEntry>(messages.Count);

        for (var i = 0; i < messages.Count; i++)
        {
            if (string.IsNullOrEmpty(messages[i].ReceiptHandle))
            {
                continue;
            }

            entries.Add(
                new DeleteMessageBatchRequestEntry(
                    i.ToString(CultureInfo.InvariantCulture),
                    messages[i].ReceiptHandle));
        }

        if (entries.Count == 0)
        {
            return;
        }

        using var clientCall = BeginClientCall();
        var response = await _client.DeleteMessageBatchAsync(
            new DeleteMessageBatchRequest(queueUrl, entries),
            cancellationToken)
            .ConfigureAwait(false);

        if (response.Failed is { Count: > 0 })
        {
            throw new InvalidOperationException(
                "One or more Amazon SQS messages could not be deleted.");
        }
    }

    private CancellationTokenSource CreateTeardownCancellation()
        => new(options.TeardownTimeout, timeProvider);

    private async Task DeleteResourcesAsync(
        SubscriptionSession session,
        CancellationToken cancellationToken)
    {
        try
        {
            await DeleteSubscriptionsAsync(session, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await DeleteQueuesAsync(session, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DeleteQueuesAsync(
        SubscriptionSession session,
        CancellationToken cancellationToken)
    {
        foreach (var queueUrl in session.GetQueueUrls())
        {
            await DeleteQueueAsync(queueUrl, cancellationToken).ConfigureAwait(false);
        }

        foreach (var queueName in session.GetUnresolvedQueueNames())
        {
            await DeleteQueueByNameAsync(queueName, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DeleteSubscriptionsAsync(
        SubscriptionSession session,
        CancellationToken cancellationToken)
    {
        if (_notificationClient is null)
        {
            return;
        }

        foreach (var subscription in session.GetSubscriptions())
        {
            if (subscription.Arn is { } subscriptionArn)
            {
                await DeleteSubscriptionAsync(subscriptionArn, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await DeleteSubscriptionByQueueAsync(subscription, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private async Task DeleteSubscriptionAsync(
        string subscriptionArn,
        CancellationToken cancellationToken)
    {
        if (subscriptionArn == "PendingConfirmation")
        {
            return;
        }

        try
        {
            using var clientCall = BeginClientCall();
            await _notificationClient!.UnsubscribeAsync(subscriptionArn, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTeardownFailure(ex))
        {
        }
    }

    private async Task DeleteSubscriptionByQueueAsync(
        SessionSubscription subscription,
        CancellationToken cancellationToken)
    {
        try
        {
            string? nextToken = null;

            do
            {
                ListSubscriptionsByTopicResponse response;

                using (BeginClientCall())
                {
                    response = await _notificationClient!.ListSubscriptionsByTopicAsync(
                        new ListSubscriptionsByTopicRequest
                        {
                            TopicArn = subscription.TopicArn,
                            NextToken = nextToken
                        },
                        cancellationToken)
                        .ConfigureAwait(false);
                }

                foreach (var topicSubscription in response.Subscriptions ?? [])
                {
                    if (topicSubscription.Endpoint == subscription.QueueArn)
                    {
                        await DeleteSubscriptionAsync(
                            topicSubscription.SubscriptionArn,
                            cancellationToken)
                            .ConfigureAwait(false);
                    }
                }

                nextToken = response.NextToken;
            }
            while (!string.IsNullOrEmpty(nextToken));
        }
        catch (Exception ex) when (IsTeardownFailure(ex))
        {
        }
    }

    private async Task DeleteQueueAsync(string queueUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var clientCall = BeginClientCall();
            await _client.DeleteQueueAsync(queueUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTeardownFailure(ex))
        {
        }
    }

    private async Task DeleteQueueByNameAsync(
        string queueName,
        CancellationToken cancellationToken)
    {
        string queueUrl;

        try
        {
            using var clientCall = BeginClientCall();
            var response = await _client.GetQueueUrlAsync(queueName, cancellationToken)
                .ConfigureAwait(false);
            queueUrl = response.QueueUrl;
        }
        catch (Exception ex) when (IsTeardownFailure(ex))
        {
            return;
        }

        await DeleteQueueAsync(queueUrl, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsTeardownFailure(Exception exception)
        => exception is ObjectDisposedException
            or OperationCanceledException
            or TimeoutException
            or HttpRequestException
            or AmazonClientException
            or AmazonServiceException;

    private static async ValueTask<bool> WriteMessageAsync(
        ChannelWriter<EventMessage> writer,
        EventMessage eventMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            if (writer.TryWrite(eventMessage))
            {
                return true;
            }

            await writer.WriteAsync(eventMessage, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            eventMessage.Dispose();
            return false;
        }
        catch (ChannelClosedException)
        {
            eventMessage.Dispose();
            return false;
        }
    }

    private static async IAsyncEnumerable<EventMessage> ReadMessagesAsync(
        ChannelReader<EventMessage> reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (true)
        {
            EventMessage? message;

            try
            {
                if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                if (!reader.TryRead(out message))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            yield return message;
        }
    }

    private static async Task WaitForPumpsAsync(
        Task?[] pumpTasks,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < pumpTasks.Length; i++)
        {
            if (pumpTasks[i] is not { } pumpTask)
            {
                continue;
            }

            try
            {
                await pumpTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is ObjectDisposedException or AmazonSQSException)
            {
            }
        }
    }

    private static EventMessage CreateMessage(Message message)
    {
        var body = Encoding.UTF8.GetBytes(message.Body ?? string.Empty);
        return CreateMessage(body);
    }

    private static EventMessage CreateMessage(ReadOnlySpan<byte> body)
    {
        var owner = MemoryPool<byte>.Shared.Rent(body.Length);
        body.CopyTo(owner.Memory.Span);

        return new EventMessage(owner, 0..body.Length, 0..0);
    }

    private static string CreateQueueName(string topic, string prefix)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(topic)).AsSpan(0, 8))
            .ToLowerInvariant();
        var normalizedPrefix = NormalizeQueueNamePrefix(prefix);

        if (normalizedPrefix.Length > 30)
        {
            normalizedPrefix = normalizedPrefix[..30];
        }

        return normalizedPrefix + "-" + hash + "-" + Guid.NewGuid().ToString("N");
    }

    private static string NormalizeQueueNamePrefix(string prefix)
    {
        var builder = new StringBuilder(prefix.Length);

        for (var i = 0; i < prefix.Length; i++)
        {
            var c = prefix[i];

            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('-');
            }
        }

        var value = builder.ToString().Trim('-');
        return value.Length == 0 ? "fusion-sub" : value;
    }

    private static string CreateSnsQueuePolicy(string queueArn, string topicArn)
    {
        var escapedQueueArn = EscapeJsonString(queueArn);
        var escapedTopicArn = EscapeJsonString(topicArn);

        return "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\","
            + "\"Principal\":{\"Service\":\"sns.amazonaws.com\"},"
            + "\"Action\":\"sqs:SendMessage\","
            + "\"Resource\":\"" + escapedQueueArn + "\","
            + "\"Condition\":{\"ArnEquals\":{\"aws:SourceArn\":\"" + escapedTopicArn + "\"}}}]}";
    }

    private static string EscapeJsonString(string value)
    {
        var builder = new StringBuilder(value.Length);

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];

            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;

                case '\\':
                    builder.Append("\\\\");
                    break;

                case '\b':
                    builder.Append("\\b");
                    break;

                case '\f':
                    builder.Append("\\f");
                    break;

                case '\n':
                    builder.Append("\\n");
                    break;

                case '\r':
                    builder.Append("\\r");
                    break;

                case '\t':
                    builder.Append("\\t");
                    break;

                default:
                    if (c < ' ')
                    {
                        builder.Append("\\u");
                        builder.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    private static void DisposeQueuedMessages(Channel<EventMessage> channel)
    {
        while (channel.Reader.TryRead(out var message))
        {
            message.Dispose();
        }
    }

    private static IAmazonSQS CreateQueueClient(AmazonSqsEventStreamOptions options)
    {
        var config = options.ConfigureClient?.Invoke() ?? CreateQueueClientConfig(options);

        if (config is null)
        {
            throw new InvalidOperationException(
                "Amazon SQS client configuration callback must return a configuration instance.");
        }

        return options.Credentials is { } credentials
            ? new AmazonSQSClient(credentials, config)
            : new AmazonSQSClient(config);
    }

    private static IAmazonSimpleNotificationService CreateNotificationClient(
        AmazonSqsEventStreamOptions options)
    {
        var config = options.ConfigureNotificationClient?.Invoke()
            ?? CreateNotificationClientConfig(options);

        if (config is null)
        {
            throw new InvalidOperationException(
                "Amazon SNS client configuration callback must return a configuration instance.");
        }

        return options.Credentials is { } credentials
            ? new AmazonSimpleNotificationServiceClient(credentials, config)
            : new AmazonSimpleNotificationServiceClient(config);
    }

    private static AmazonSQSConfig CreateQueueClientConfig(AmazonSqsEventStreamOptions options)
    {
        var config = new AmazonSQSConfig();

        if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
        {
            config.ServiceURL = options.ServiceUrl;

            if (!string.IsNullOrWhiteSpace(options.Region))
            {
                config.AuthenticationRegion = options.Region;
            }

            return config;
        }

        if (!string.IsNullOrWhiteSpace(options.Region))
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }

        return config;
    }

    private static AmazonSimpleNotificationServiceConfig CreateNotificationClientConfig(
        AmazonSqsEventStreamOptions options)
    {
        var config = new AmazonSimpleNotificationServiceConfig();

        if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
        {
            config.ServiceURL = options.ServiceUrl;

            if (!string.IsNullOrWhiteSpace(options.Region))
            {
                config.AuthenticationRegion = options.Region;
            }

            return config;
        }

        if (!string.IsNullOrWhiteSpace(options.Region))
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }

        return config;
    }

    private readonly struct ClientCall(AmazonSqsEventStreamBroker broker) : IDisposable
    {
        public void Dispose() => broker.EndClientCall();
    }

    private sealed class SqsSubscription(
        AmazonSqsEventStreamBroker broker,
        SubscriptionSession session,
        string[] topics,
        Func<Channel<EventMessage>> createMessageChannel) : IEventStreamSubscription
    {
        private readonly string?[] _queueUrls = new string?[topics.Length];
        private readonly Task?[] _pumpTasks = new Task?[topics.Length];
        private Channel<EventMessage>? _channel;
        private int _disposed;

        public async Task StartAsync()
        {
            for (var i = 0; i < topics.Length; i++)
            {
                _queueUrls[i] = await broker
                    .CreateQueueAsync(topics[i], session, session.Token)
                    .ConfigureAwait(false);
            }

            if (topics.Length > 1)
            {
                _channel = createMessageChannel();

                for (var i = 0; i < topics.Length; i++)
                {
                    _pumpTasks[i] = broker.PumpMessagesAsync(
                        _queueUrls[i]!,
                        _channel.Writer,
                        session.Token);
                }
            }
        }

        public async IAsyncEnumerable<EventMessage> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed == 1, this);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                session.Token);

            var messages = _channel is null
                ? broker.ReadQueueAsync(_queueUrls[0]!, linked.Token)
                : ReadMessagesAsync(_channel.Reader, linked.Token);

            await foreach (var message in messages.ConfigureAwait(false))
            {
                yield return message;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            try
            {
                session.Cancel();

                using var teardown = broker.CreateTeardownCancellation();
                await broker.DeleteResourcesAsync(session, teardown.Token).ConfigureAwait(false);
                await WaitForPumpsAsync(_pumpTasks, teardown.Token).ConfigureAwait(false);
            }
            finally
            {
                broker.RemoveSession(session);

                if (_channel is not null)
                {
                    _channel.Writer.TryComplete();
                    DisposeQueuedMessages(_channel);
                }

                session.Dispose();
            }
        }
    }

    private sealed class SessionSubscription(string topicArn, string queueArn)
    {
        private string? _arn;

        public string TopicArn { get; } = topicArn;

        public string QueueArn { get; } = queueArn;

        public string? Arn
        {
            get => Volatile.Read(ref _arn);
            set => Volatile.Write(ref _arn, string.IsNullOrWhiteSpace(value) ? null : value);
        }
    }

    private sealed class SubscriptionSession(CancellationToken cancellationToken) : IDisposable
    {
        private readonly CancellationTokenSource _cts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        private readonly Dictionary<string, string?> _queues = [];
        private readonly List<SessionSubscription> _subscriptions = [];

        public CancellationToken Token => _cts.Token;

        public void AddQueueName(string queueName)
        {
            lock (_queues)
            {
                _queues[queueName] = null;
            }
        }

        public void SetQueueUrl(string queueName, string queueUrl)
        {
            lock (_queues)
            {
                _queues[queueName] = queueUrl;
            }
        }

        public string[] GetQueueUrls()
        {
            lock (_queues)
            {
                return [.. _queues.Values.OfType<string>()];
            }
        }

        public string[] GetUnresolvedQueueNames()
        {
            lock (_queues)
            {
                return [.. _queues.Where(q => q.Value is null).Select(q => q.Key)];
            }
        }

        public SessionSubscription AddSubscription(string topicArn, string queueArn)
        {
            var subscription = new SessionSubscription(topicArn, queueArn);

            lock (_subscriptions)
            {
                _subscriptions.Add(subscription);
            }

            return subscription;
        }

        public SessionSubscription[] GetSubscriptions()
        {
            lock (_subscriptions)
            {
                return [.. _subscriptions];
            }
        }

        public void Cancel()
        {
            if (!_cts.IsCancellationRequested)
            {
                _cts.Cancel();
            }
        }

        public void Dispose()
        {
            _cts.Dispose();
        }
    }
}
