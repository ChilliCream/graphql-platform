using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxRelayReportTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private const MessageDeliveryKind Sending = MessageDeliveryKind.TransportSending;
    private const MessageDeliveryKind Enqueued = MessageDeliveryKind.Enqueued;
    private const MessageDeliveryKind Sent = MessageDeliveryKind.TransportSent;
    private const MessageDeliveryKind SendFailed = MessageDeliveryKind.TransportFailed;
    private const MessageDeliveryKind Expired = MessageDeliveryKind.Expired;
    private const MessageDeliveryKind Scheduled = MessageDeliveryKind.Scheduled;
    private const MessageDeliveryKind Staged = MessageDeliveryKind.OutboxStaged;
    private const MessageDeliveryKind Relayed = MessageDeliveryKind.OutboxRelayed;
    private const MessageDeliveryKind RelayFailed = MessageDeliveryKind.OutboxRelayFailed;

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_retryDelay = TimeSpan.FromSeconds(10);
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProcessAsync_Should_ReportRelayedAfterTransportSent_When_RowIsSent()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        await using var provider = await CreateProviderAsync(connectionString, reports);
        var transactionId = Guid.NewGuid();
        var id = await MessageRows.InsertOutboxAsync(
            connectionString,
            CreateEnvelope(provider, "A"),
            transactionId,
            timesSent: 0,
            dueIn: TimeSpan.Zero,
            TestToken);
        var rowsWhenReported = 0L;
        reports.OnRelayed = () => rowsWhenReported = CountRows(connectionString);

        // act
        await using (StartProcessor(provider))
        {
            await reports.WaitForOutcomesAsync(1);
        }

        // assert
        Assert.Equal(
            [(Sending, null), (Enqueued, null), (Sent, null), (Relayed, id)],
            reports.Rows);
        Assert.Equal("A", reports.Events[^1].Envelope?.MessageId);
        Assert.Equal(transactionId, reports.Events[^1].TransactionId);
        Assert.Equal(1, rowsWhenReported);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportRelayFailedThenRelayed_When_SecondSendSucceeds()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        var dispatch = new ScriptedDispatch(static attempt => attempt.Number == 1
            ? throw new InvalidOperationException("The broker is unreachable.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, reports, dispatch);
        var id = await MessageRows.InsertOutboxAsync(
            connectionString,
            CreateEnvelope(provider, "A"),
            TestToken);

        // act
        await using (StartProcessor(provider))
        {
            await reports.WaitForOutcomesAsync(1);
            await RetryNowAsync(connectionString, provider);
            await reports.WaitForOutcomesAsync(1);
        }

        // assert
        var failed = reports.Outcomes[0];
        Assert.Equal([(RelayFailed, id), (Relayed, id)], reports.OutcomeRows);
        Assert.Equal("A", failed.Envelope?.MessageId);
        Assert.Equal("The broker is unreachable.", failed.Exception?.Message);
        Assert.Equal(
            (s_retryDelay, ParkedDeliveryKind.OutboxRelay),
            (failed.Delay, failed.Parked));
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportRelayFailed_When_EnvelopeCannotBeRead()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        await using var provider = await CreateProviderAsync(connectionString, reports);
        var id = await MessageRows.InsertOutboxAsync(
            connectionString,
            "[]",
            timesSent: 0,
            TestToken);

        // act
        await using (StartProcessor(provider))
        {
            await reports.WaitForOutcomesAsync(1);
        }

        // assert
        var failed = Assert.Single(reports.Events);
        Assert.Equal((RelayFailed, id, null), (failed.Kind, failed.OutboxRowId, failed.Envelope));
        Assert.Equal(
            $"Could not deserialize message body for message with ID {id}. "
            + "The message will be retried.",
            Assert.IsType<InvalidOperationException>(failed.Exception).Message);
        Assert.Equal(s_retryDelay, failed.Delay);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportRelayFailed_When_DestinationCannotBeResolved()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        await using var provider = await CreateProviderAsync(connectionString, reports);
        var envelope = CreateEnvelope(provider, "A", destinationAddress: "nowhere://unknown");
        var id = await MessageRows.InsertOutboxAsync(connectionString, envelope, TestToken);

        // act
        await using (StartProcessor(provider))
        {
            await reports.WaitForOutcomesAsync(1);
        }

        // assert
        var failed = Assert.Single(reports.Events);
        Assert.Equal(
            (RelayFailed, id, "A"),
            (failed.Kind, failed.OutboxRowId, failed.Envelope?.MessageId));
        Assert.Equal(
            "Could not resolve a dispatch endpoint for the destination nowhere://unknown "
            + $"of message with ID {id}. The message will be retried.",
            Assert.IsType<InvalidOperationException>(failed.Exception).Message);
        Assert.Equal(s_retryDelay, failed.Delay);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportExpiredThenRelayed_When_RowHasExpired()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        await using var provider = await CreateProviderAsync(connectionString, reports);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(-1);
        var envelope = CreateEnvelope(provider, "A", deliverBy: deadline);
        var id = await MessageRows.InsertOutboxAsync(connectionString, envelope, TestToken);

        // act
        await using (StartProcessor(provider))
        {
            await reports.WaitForOutcomesAsync(1);
        }

        // assert
        Assert.Equal([(Expired, id), (Relayed, id)], reports.Rows);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportScheduledThenRelayed_When_RowIsScheduledForLater()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        await using var provider = await CreateProviderAsync(connectionString, reports);
        var due = DateTimeOffset.UtcNow.AddHours(1);
        var envelope = CreateEnvelope(provider, "A", scheduledTime: due);
        var id = await MessageRows.InsertOutboxAsync(connectionString, envelope, TestToken);

        // act
        await using (StartProcessor(provider))
        {
            await reports.WaitForOutcomesAsync(1);
        }

        // assert
        Assert.Equal([(Scheduled, id), (Relayed, id)], reports.Rows);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportNothingForLaterRow_When_EarlierRowOfTransactionFails()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        var dispatch = new ScriptedDispatch(static attempt => attempt.MessageId == "B"
            ? throw new InvalidOperationException("The broker rejected the message.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, reports, dispatch);
        var transactionId = Guid.NewGuid();
        var ids = new List<Guid>();
        foreach (var messageId in new[] { "A", "B", "C" })
        {
            ids.Add(await MessageRows.InsertOutboxAsync(
                connectionString,
                CreateEnvelope(provider, messageId),
                transactionId,
                timesSent: 0,
                dueIn: TimeSpan.Zero,
                TestToken));
        }

        // act
        await using (StartProcessor(provider))
        {
            await reports.WaitForOutcomesAsync(2);
            // The attempt count of the failed row is visible once its batch has ended.
            await MessageRows.WaitForOutboxTimesSentAsync(
                connectionString, ids[1], 1, s_timeout, TestToken);
        }

        // assert
        Assert.Equal([(Relayed, ids[0]), (RelayFailed, ids[1])], reports.OutcomeRows);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportNothingForWaitingRow_When_RowWithSameOrderingKeyFails()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        var dispatch = new ScriptedDispatch(
            static attempt => attempt is { MessageId: "A", Number: 1 }
                ? throw new InvalidOperationException("The broker is unreachable.")
                : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, reports, dispatch);
        var first = OutboxMessageIdGenerator.Next();
        var second = OutboxMessageIdGenerator.Next();
        await MessageRows.InsertOutboxAsync(
            connectionString,
            CreateEnvelope(provider, "A"),
            first,
            Guid.NewGuid(),
            orderingKey: "key",
            dueIn: TimeSpan.Zero,
            TestToken);
        await MessageRows.InsertOutboxAsync(
            connectionString,
            CreateEnvelope(provider, "B"),
            second,
            Guid.NewGuid(),
            orderingKey: "key",
            dueIn: TimeSpan.Zero,
            TestToken);

        // act
        await using (StartProcessor(provider))
        {
            await reports.WaitForOutcomesAsync(1);
            await RetryNowAsync(connectionString, provider);
            await reports.WaitForOutcomesAsync(2);
        }

        // assert
        Assert.Equal(
            [(RelayFailed, first), (Relayed, first), (Relayed, second)],
            reports.OutcomeRows);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportNoOutcome_When_RelayStopsDuringSend()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interrupted =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatch = new ScriptedDispatch(async _ =>
        {
            sending.SetResult();
            await interrupted.Task;
        });
        await using var provider = await CreateProviderAsync(connectionString, reports, dispatch);
        await MessageRows.InsertOutboxAsync(
            connectionString,
            CreateEnvelope(provider, "A"),
            TestToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var processing = StartProcessing(provider, cancellation.Token);
        await sending.Task.WaitAsync(s_timeout, TestToken);

        // act
        await cancellation.CancelAsync();
        interrupted.SetException(new OperationCanceledException(cancellation.Token));
        await processing.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal([(Sending, null), (SendFailed, null)], reports.Rows);
        Assert.Equal(1, await MessageRows.CountOutboxAsync(connectionString, TestToken));
    }

    [Fact]
    public async Task RequestAsync_Should_ReportRelayed_When_ReplyIsSentAfterHandlerCommit()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var reports = new RelayReports();
        // No outbox worker runs, so only the send after the commit can relay the reply.
        await using var provider = await CreateProviderAsync(connectionString, reports);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.RequestAsync(new ReportRequest(), TestToken)
            .AsTask()
            .WaitAsync(s_timeout, TestToken);
        await reports.WaitForOutcomesAsync(1);

        // assert
        var staged = Assert.Single(reports.Events, e => e.Kind == Staged);
        var relayed = Assert.Single(reports.Outcomes);
        Assert.Equal((Relayed, staged.OutboxRowId), (relayed.Kind, relayed.OutboxRowId));
        Assert.Equal(staged.TransactionId, relayed.TransactionId);
    }

    private static MessageEnvelope CreateEnvelope(
        IServiceProvider provider,
        string messageId,
        string? destinationAddress = null,
        DateTimeOffset? deliverBy = null,
        DateTimeOffset? scheduledTime = null)
    {
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var type = runtime.GetMessageType(typeof(ReportEvent));

        return new MessageEnvelope
        {
            MessageId = messageId,
            MessageType = type.Identity,
            ContentType = MessageContentType.Json.Value,
            DestinationAddress =
                destinationAddress ?? runtime.GetPublishEndpoint(type).Address.ToString(),
            DeliverBy = deliverBy,
            ScheduledTime = scheduledTime,
            Body = JsonSerializer.SerializeToUtf8Bytes(new ReportEvent(messageId))
        };
    }

    private static async Task<ServiceProvider> CreateProviderAsync(
        string connectionString,
        RelayReports reports,
        ScriptedDispatch? dispatch = null)
    {
        var services = new ServiceCollection();
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TestDbContext>(ef =>
        {
            ef.UsePostgresOutbox();
            ef.UseTransaction();
        });
        builder.AddRequestHandler<ReportRequestHandler>();
        builder.AddDiagnosticEventListener(reports);
        builder.AddInMemory(t =>
        {
            t.DeclareQueue("report");
            t.DispatchEndpoint("report").ToQueue("report").Publish<ReportEvent>();
        });

        var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);
        dispatch?.InterceptPublishEndpoint<ReportEvent>(runtime);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        await db.Database.EnsureCreatedAsync(TestToken);

        return provider;
    }

    private static Task StartProcessing(
        IServiceProvider provider,
        CancellationToken cancellationToken)
        => provider
            .GetRequiredKeyedService<PostgresOutboxProcessor>(typeof(TestDbContext))
            .ProcessAsync(cancellationToken);

    private static RunningProcessor StartProcessor(IServiceProvider provider)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        return new RunningProcessor(StartProcessing(provider, cancellation.Token), cancellation);
    }

    // The relay holds the failed row locked until it has stored the retry delay, so the update
    // that makes the row due applies afterwards.
    private static async Task RetryNowAsync(string connectionString, IServiceProvider provider)
    {
        await MessageRows.MakeOutboxDueAsync(connectionString, TestToken);
        provider.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext)).Set();
    }

    private static long CountRows(string connectionString)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand("SELECT COUNT(*) FROM outbox_messages", connection);

        return (long)command.ExecuteScalar()!;
    }

    public sealed record ReportEvent(string Name);

    public sealed record ReportRequest : IEventRequest<ReportResponse>;

    public sealed record ReportResponse;

    public sealed class ReportRequestHandler : IEventRequestHandler<ReportRequest, ReportResponse>
    {
        public ValueTask<ReportResponse> HandleAsync(
            ReportRequest request,
            CancellationToken cancellationToken)
            => new(new ReportResponse());
    }

    private sealed class RelayReports : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly List<MessageDeliveryEvent> _events = [];
        private readonly SemaphoreSlim _outcomes = new(0);

        public Action? OnRelayed { get; set; }

        public MessageDeliveryEvent[] Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public MessageDeliveryEvent[] Outcomes
            => [.. Events.Where(e => e.Kind is Relayed or RelayFailed)];

        public (MessageDeliveryKind Kind, Guid? RowId)[] Rows => ToRows(Events);

        public (MessageDeliveryKind Kind, Guid? RowId)[] OutcomeRows => ToRows(Outcomes);

        public async Task WaitForOutcomesAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                await _outcomes.WaitAsync(TestToken).WaitAsync(s_timeout, TestToken);
            }
        }

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind
                is not (Sending or Enqueued or Sent or SendFailed or Expired or Scheduled
                    or Staged or Relayed or RelayFailed))
            {
                return;
            }

            if (delivery.Kind == Relayed)
            {
                OnRelayed?.Invoke();
            }

            lock (_events)
            {
                _events.Add(delivery);
            }

            if (delivery.Kind is Relayed or RelayFailed)
            {
                _outcomes.Release();
            }
        }

        private static (MessageDeliveryKind, Guid?)[] ToRows(MessageDeliveryEvent[] events)
            => [.. events.Select(e => (e.Kind, e.OutboxRowId))];
    }

    // Stops the processor like a host does and waits until it has returned.
    private sealed class RunningProcessor(Task processing, CancellationTokenSource cancellation)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await cancellation.CancelAsync();
            await processing.WaitAsync(s_timeout, TestToken);
            cancellation.Dispose();
        }
    }
}
