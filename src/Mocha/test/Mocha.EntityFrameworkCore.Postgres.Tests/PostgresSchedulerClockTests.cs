using System.Data;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Scheduling;
using Mocha.TestHelpers;
using Mocha.Transport.InMemory;
using Npgsql;
using static Mocha.MessageDeliveryKind;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

/// <summary>
/// The stored scheduler on a host clock that is years away from the clock of the database.
/// </summary>
public sealed class PostgresSchedulerClockTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    // The longest time the scheduler signal waits before the dispatcher looks again.
    private static readonly TimeSpan s_signalCap = TimeSpan.FromMinutes(5);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_SendMessage_When_ClockReachesTheDueTime(int year)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(year));
        // The due time has a fraction of a microsecond, which the database cannot store.
        var dueTime = StartOf(year) + TimeSpan.FromHours(1);
        await scheduler.InsertAsync("A", dueTime);
        scheduler.Start();
        var first = await scheduler.NextWaitAsync();
        var attemptsBeforeDueTime = scheduler.Dispatch.AttemptsOf("A");

        // act
        scheduler.Clock.Advance(TimeSpan.FromHours(1));
        var sent = await scheduler.NextAttemptAsync();

        // assert
        Assert.Equal(0, attemptsBeforeDueTime);
        // The database stores whole microseconds.
        Assert.InRange((first.WakeTime - dueTime).Duration().Ticks, 0, 9);
        Assert.Equal(("A", dueTime), (sent.Name, sent.Time));
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_QueryOnce_When_ClockStandsStillBeforeTheDueTime(int year)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(year));
        await scheduler.InsertAsync("A", StartOf(year) + TimeSpan.FromHours(1));
        scheduler.Start();
        var first = await scheduler.NextWaitAsync();
        var beforeClockMoved = (scheduler.Passes, first.Task.IsCompleted);

        // act
        scheduler.Clock.Advance(s_signalCap);
        var second = await scheduler.NextWaitAsync();

        // assert
        Assert.Equal((1, false), beforeClockMoved);
        Assert.Equal((2, false), (scheduler.Passes, second.Task.IsCompleted));
        Assert.Equal(0, scheduler.Dispatch.AttemptsOf("A"));
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_KeepTheDueTimeAndLeaseTheRow_When_SendFails(int year)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(year), failFirstSend: true);
        var dueTime = new DateTimeOffset(year, 1, 1, 11, 0, 0, TimeSpan.Zero);
        await scheduler.InsertAsync("A", dueTime);

        // act
        scheduler.Start();
        await scheduler.NextWaitAsync();

        // assert
        var (scheduledTime, secondsLeased) = await scheduler.ReadTimesAsync();
        Assert.Equal(dueTime.UtcDateTime, scheduledTime);
        Assert.InRange(Assert.IsType<double>(secondsLeased), 5, 10);
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_RetryMessage_When_LeaseEndedWhileClockStandsStill(
        int year)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(year), failFirstSend: true);
        await scheduler.InsertAsync("A", StartOf(year));
        scheduler.Start();
        await scheduler.NextAttemptAsync();
        await scheduler.NextWaitAsync();
        await scheduler.ExecuteAsync(
            """UPDATE "scheduled_messages" SET "leased_until" = NOW() - INTERVAL '1 second';""");

        // act
        scheduler.Signal.Notify(StartOf(year));
        var retried = await scheduler.NextAttemptAsync();

        // assert
        Assert.Equal((2, StartOf(year)), (retried.Number, retried.Time));
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_SendLeasedMessage_When_LeaseEndsWhileClockStandsStill(
        int year)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(year));
        await scheduler.InsertAsync("A", StartOf(year));
        await scheduler.LeaseAsync(TimeSpan.FromSeconds(1));

        // act
        scheduler.Start();
        var first = await scheduler.NextWaitAsync();
        var sent = await scheduler.NextAttemptAsync();

        // assert
        Assert.Equal(StartOf(year), sent.Time);
        // A dispatcher that queries in a loop passes hundreds of times in a second.
        Assert.InRange(sent.Passes, 1, 3);
        // The wait for the signal that ran beside the wait for the lease has ended.
        Assert.True(first.Task.IsCompleted);
    }

    [Fact]
    public async Task ProcessAsync_Should_SendNewMessage_When_ItOnlyWaitsForALease()
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(2050));
        await scheduler.InsertAsync("A", StartOf(2050));
        await scheduler.LeaseAsync(TimeSpan.FromHours(1));
        scheduler.Start();
        await scheduler.NextWaitAsync();

        // act
        await scheduler.PublishAsync("B", StartOf(2050));
        var sent = await scheduler.NextAttemptAsync();

        // assert
        Assert.Equal("B", sent.Name);
    }

    [Fact]
    public async Task ProcessAsync_Should_SendNewMessage_When_ItArrivesBeforeTheWait()
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(2050));
        await scheduler.InsertAsync("A", StartOf(2050));
        await scheduler.LeaseAsync(TimeSpan.FromHours(1));
        // Runs after the dispatcher has read when to wake up and before it waits.
        scheduler.Signal.BeforeNextWait = () => scheduler.PublishAsync("B", StartOf(2050));

        // act
        scheduler.Start();
        var sent = await scheduler.NextAttemptAsync();

        // assert
        Assert.Equal("B", sent.Name);
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_NotSendHeldMessage_When_AnotherDispatcherSendsIt(int year)
    {
        // arrange
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldInterval = TimeSpan.FromMilliseconds(500);
        await using var holder = await CreateSchedulerAsync(StartOf(year), release: release.Task);
        await using var other = await CreateSchedulerAsync(
            StartOf(year),
            connectionString: holder.ConnectionString);
        other.Options.HeldMessagePollingInterval = heldInterval;
        await holder.InsertAsync("A", StartOf(year));
        holder.Start();
        await holder.NextAttemptAsync();

        // act
        other.Start();
        var first = await other.NextWaitAsync();
        var second = await other.NextWaitAsync();
        release.SetResult();
        await holder.NextWaitAsync();

        // assert
        Assert.Equal(0, other.Dispatch.AttemptsOf("A"));
        Assert.Equal(1, holder.Dispatch.AttemptsOf("A"));
        Assert.Equal(
            0L,
            await holder.ExecuteAsync("""SELECT COUNT(*) FROM "scheduled_messages";"""));
        // A timer can fire a few milliseconds early.
        Assert.InRange(
            Stopwatch.GetElapsedTime(first.Started, second.Started),
            heldInterval - TimeSpan.FromMilliseconds(50),
            s_timeout);
    }

    [Fact]
    public async Task ProcessAsync_Should_RetryUnroutableMessage_When_LeaseEndsAndClockStandsStill()
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(2050));
        await scheduler.InsertAsync("A", StartOf(2050), "nowhere://host/queue");
        scheduler.Start();
        await scheduler.NextUnroutableAsync();
        await scheduler.NextWaitAsync();
        await scheduler.LeaseAsync(TimeSpan.FromSeconds(1));

        // act
        scheduler.Signal.Notify(StartOf(2050));
        await scheduler.NextUnroutableAsync();

        // assert
        Assert.Equal(StartOf(2050), scheduler.Clock.GetUtcNow());
    }

    [Theory]
    // A redelivery does not fall back to the destination of its envelope, which can be resolved.
    [InlineData(1, null)]
    // Another message falls back, and the destination of its envelope cannot be resolved either.
    [InlineData(0, "nowhere://host/other")]
    public async Task ProcessAsync_Should_KeepTheRow_When_StoredAddressCannotBeResolved(
        int delayedRetryCount,
        string? destinationAddress)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(2050));
        scheduler.Options.CriticalAttemptInterval = 1;
        var id = await scheduler.InsertAsync(
            "A",
            StartOf(2050),
            destinationAddress,
            delayedRetryCount);
        await scheduler.ExecuteAsync(
            """UPDATE "scheduled_messages" SET "endpoint_address" = 'nowhere://host/queue';""");

        // act
        scheduler.Start();
        var warning = await scheduler.NextUnroutableAsync();
        var critical = await scheduler.NextUnroutableAsync();
        await scheduler.NextWaitAsync();

        // assert
        var unresolved =
            "Could not resolve a dispatch endpoint for the destination nowhere://host/queue of "
            + $"scheduled message with ID {id}. The message will be retried.";
        Assert.Equal(unresolved, warning);
        Assert.Equal(
            $"Scheduled message {id} (message ID A, type {scheduler.MessageType}) to "
            + "nowhere://host/queue failed on attempt 1. The message is retried.",
            critical);
        Assert.Equal(
            unresolved,
            Assert.Single(scheduler.Events.Of(ScheduleRelayFailed)).Exception!.Message);
        Assert.Equal(0, scheduler.Dispatch.AttemptsOf("A"));
        Assert.Equal(
            "nowhere://host/queue",
            await scheduler.ExecuteAsync(
                """SELECT "endpoint_address" FROM "scheduled_messages";"""));
    }

    [Fact]
    public async Task ProcessAsync_Should_SendToTheEnvelope_When_StoredAddressCannotBeResolved()
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(2050));
        await scheduler.InsertAsync("A", StartOf(2050));
        await scheduler.ExecuteAsync(
            """UPDATE "scheduled_messages" SET "endpoint_address" = 'nowhere://host/queue';""");

        // act
        scheduler.Start();
        var sent = await scheduler.NextAttemptAsync();
        await scheduler.NextWaitAsync();

        // assert
        Assert.Equal("A", sent.Name);
        Assert.Equal(
            0L,
            await scheduler.ExecuteAsync("""SELECT COUNT(*) FROM "scheduled_messages";"""));
    }

    [Fact]
    public async Task ProcessAsync_Should_NameTheStoredAddress_When_SendFailsRepeatedly()
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(2050));
        scheduler.Options.CriticalAttemptInterval = 1;
        scheduler.AlwaysFails = "A";
        await scheduler.PublishAsync("A", StartOf(2050));
        // The stored address of the queue differs from the destination of the envelope.
        var entry = await scheduler.ExecuteAsync(
            """
            SELECT 'Scheduled message ' || "id" || ' (message ID ' || ("envelope" ->> 'messageId')
                || ', type ' || ("envelope" ->> 'messageType') || ') to ' || "endpoint_address"
                || ' failed on attempt 1. The message is retried.'
            FROM "scheduled_messages";
            """);

        // act
        scheduler.Start();
        var critical = await scheduler.NextUnroutableAsync();

        // assert
        Assert.Equal(entry, critical);
    }

    [Fact]
    public async Task ProcessAsync_Should_SendDueMessage_When_AnotherIsScheduledForMaxValue()
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(2050));
        await scheduler.PublishAsync("A", DateTimeOffset.MaxValue);
        scheduler.Start();
        // The first wait returns at once for the signal of the publish.
        await scheduler.NextWaitAsync();
        var idle = await scheduler.NextWaitAsync();

        // act
        await scheduler.PublishAsync("B", StartOf(2050));
        var sent = await scheduler.NextAttemptAsync();

        // assert
        Assert.Equal(DateTimeOffset.MaxValue, idle.WakeTime);
        Assert.Equal("B", sent.Name);
    }

    [Fact]
    public async Task PublishAsync_Should_WriteTheTimeOfTheHost_When_MessageIsStored()
    {
        // arrange
        // No dispatcher runs, so the row stays.
        await using var scheduler = await CreateSchedulerAsync(StartOf(2050));

        // act
        await scheduler.PublishAsync("A", StartOf(2050) + TimeSpan.FromHours(1));

        // assert
        // The database stores whole microseconds.
        Assert.Equal(
            StartOf(2050).UtcDateTime.AddTicks(-5),
            await scheduler.ExecuteAsync("""SELECT "created_at" FROM "scheduled_messages";"""));
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_UseTheNamesOfTheModel_When_TableAndColumnsAreRenamed(
        int year)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync<RenamedDbContext>(
            StartOf(year),
            failFirstSend: true);
        await scheduler.PublishAsync("A", StartOf(year));
        scheduler.Start();
        await scheduler.NextAttemptAsync();
        // The first wait returns at once for the signal of the publish.
        await scheduler.NextWaitAsync();
        await scheduler.NextWaitAsync();
        var leased = await scheduler.ExecuteAsync(
            """
            SELECT "busy_until" > NOW() AND "attempts" = 1 AND "failure" IS NOT NULL
                AND "send_to" IS NOT NULL
            FROM "app"."deferred";
            """);
        await scheduler.ExecuteAsync("""UPDATE "app"."deferred" SET "busy_until" = NOW();""");

        // act
        scheduler.Signal.Notify(StartOf(year));
        await scheduler.NextAttemptAsync();
        await scheduler.NextWaitAsync();

        // assert
        Assert.Equal(true, leased);
        Assert.Equal(
            0L,
            await scheduler.ExecuteAsync("""SELECT COUNT(*) FROM "app"."deferred";"""));
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_SendNewerMessageFirst_When_OlderOneKeepsFailing(int year)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(year));
        scheduler.AlwaysFails = "A";
        await scheduler.InsertAsync("A", StartOf(year) - TimeSpan.FromHours(2));
        await scheduler.InsertAsync("B", StartOf(year) - TimeSpan.FromHours(1));
        // Stands for a pause that lasts as long as the lease: it has ended at the next claim.
        scheduler.AfterPass = () => scheduler.ExecuteAsync(
            """
            UPDATE "scheduled_messages" SET "leased_until" = NOW() - INTERVAL '1 second'
            WHERE "leased_until" > NOW();
            """);

        // act
        scheduler.Start();
        var first = await scheduler.NextAttemptAsync();
        var second = await scheduler.NextAttemptAsync();
        var third = await scheduler.NextAttemptAsync();
        // A keeps its next lease, so the dispatcher comes to rest
        // and sends nothing when it is stopped.
        scheduler.AfterPass = null;
        await scheduler.NextWaitAsync();

        // assert
        Assert.Equal(("A", 1, 0), (first.Name, first.Number, first.Passes));
        Assert.Equal(("B", 1, 1), (second.Name, second.Number, second.Passes));
        Assert.Equal(("A", 2), (third.Name, third.Number));
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_RetryInTheOrderOfTheLeases_When_TwoMessagesFailed(
        int year)
    {
        // arrange
        await using var scheduler = await CreateSchedulerAsync(StartOf(year));
        await scheduler.InsertAsync("A", StartOf(year) - TimeSpan.FromHours(2));
        await scheduler.InsertAsync("B", StartOf(year) - TimeSpan.FromHours(1));
        // Both have failed, and the lease of A, which is due earlier, ended after the lease of B.
        await scheduler.ExecuteAsync(
            """
            UPDATE "scheduled_messages"
            SET "times_sent" = 1,
                "leased_until" = NOW() - CASE
                    WHEN "scheduled_time" =
                        (SELECT MIN("scheduled_time") FROM "scheduled_messages")
                    THEN INTERVAL '1 second'
                    ELSE INTERVAL '2 seconds'
                END;
            """);

        // act
        scheduler.Start();
        var first = await scheduler.NextAttemptAsync();
        var second = await scheduler.NextAttemptAsync();

        // assert
        Assert.Equal(("B", "A"), (first.Name, second.Name));
    }

    private static DateTimeOffset StartOf(int year)
        => new DateTimeOffset(year, 1, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_565);

    private Task<Scheduler> CreateSchedulerAsync(
        DateTimeOffset start,
        bool failFirstSend = false,
        Task? release = null,
        string? connectionString = null)
        => CreateSchedulerAsync<TestDbContext>(start, failFirstSend, release, connectionString);

    private async Task<Scheduler> CreateSchedulerAsync<TContext>(
        DateTimeOffset start,
        bool failFirstSend = false,
        Task? release = null,
        string? connectionString = null)
        where TContext : DbContext
    {
        connectionString ??= await fixture.CreateDatabaseAsync();
        var clock = new FakeTimeProvider(start);
        var signal = new ProbeSignal(clock);
        var logs = new UnroutableLogs();
        var events = new DeliveryRecorder();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<ISchedulerSignal>(signal);
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddDbContext<TContext>(o => o.UseTestNpgsql(connectionString));
        var builder = services.AddMessageBus();
        builder.AddDiagnosticEventListener(events);
        builder.AddEntityFramework<TContext>(ef => ef.UsePostgresScheduling());
        // The transport has no scheduling store of its own here, so Postgres stores the messages.
        var transport = new InMemoryMessagingTransport(t =>
        {
            t.DeclareQueue("clock");
            t.DispatchEndpoint("clock").ToQueue("clock").Publish<ClockEvent>();
        });
        builder.ConfigureMessageBus(b => b.AddTransport(transport));

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);
        var options = provider
            .GetRequiredService<IOptionsMonitor<PostgresScheduledMessageOptions>>()
            .Get(typeof(TContext).FullName);
        var scheduler = new Scheduler(connectionString, provider, options, clock, signal, logs)
        {
            Events = events
        };
        scheduler.Dispatch = new ScriptedDispatch(async attempt =>
        {
            var name = scheduler.Record(attempt);

            if ((failFirstSend && attempt.Number == 1) || name == scheduler.AlwaysFails)
            {
                throw new InvalidOperationException("The broker is unreachable.");
            }

            if (release is not null)
            {
                await release.WaitAsync(s_timeout, TestToken);
            }

            await attempt.SendAsync();
        });
        scheduler.Dispatch.InterceptPublishEndpoint<ClockEvent>(runtime);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TContext>()
            .Database.EnsureCreatedAsync(TestToken);
        // Creating the tables commits a transaction of the context, which signals the scheduler.
        await signal.TakePendingSignalAsync(TestToken);

        return scheduler;
    }

    public sealed record ClockEvent(string Name);

    public sealed class RenamedDbContext(DbContextOptions<RenamedDbContext> options)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresScheduledMessages();
            modelBuilder.Entity<ScheduledMessage>(entity =>
            {
                entity.ToTable("deferred", "app");
                entity.Property(x => x.Id).HasColumnName("message_key");
                entity.Property(x => x.Envelope).HasColumnName("payload");
                entity.Property(x => x.EndpointAddress).HasColumnName("send_to");
                entity.Property(x => x.ScheduledTime).HasColumnName("due_at");
                entity.Property(x => x.LeasedUntil).HasColumnName("busy_until");
                entity.Property(x => x.TimesSent).HasColumnName("attempts");
                entity.Property(x => x.MaxAttempts).HasColumnName("attempt_limit");
                entity.Property(x => x.LastError).HasColumnName("failure");
                entity.Property(x => x.CreatedAt).HasColumnName("stored_at");
            });
        }
    }

    private sealed class Scheduler : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly UnroutableLogs _logs;
        private readonly Channel<Attempt> _attempts = Channel.CreateUnbounded<Attempt>();
        private readonly CancellationTokenSource _cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        private Task _processing = Task.CompletedTask;
        private int _passes;

        public Scheduler(
            string connectionString,
            ServiceProvider provider,
            PostgresScheduledMessageOptions options,
            FakeTimeProvider clock,
            ProbeSignal signal,
            UnroutableLogs logs)
        {
            _provider = provider;
            _logs = logs;
            ConnectionString = connectionString;
            Options = options;
            Clock = clock;
            Signal = signal;

            // The pause after a failed send runs in real time.
            options.FailurePause = TimeSpan.FromMilliseconds(100);

            // A pass of the dispatcher ends when it closes its connection.
            var createConnection = options.CreateConnection;
            options.CreateConnection = services =>
            {
                var connection = createConnection(services);
                connection.StateChange += (_, args) =>
                {
                    if (args.CurrentState == ConnectionState.Closed)
                    {
                        Interlocked.Increment(ref _passes);
                        AfterPass?.Invoke().GetAwaiter().GetResult();
                    }
                };
                return connection;
            };
        }

        public string ConnectionString { get; }

        public PostgresScheduledMessageOptions Options { get; }

        public FakeTimeProvider Clock { get; }

        public ProbeSignal Signal { get; }

        public required DeliveryRecorder Events { get; init; }

        public string MessageType
            => _provider
                .GetRequiredService<IMessagingRuntime>()
                .GetMessageType(typeof(ClockEvent))
                .Identity;

        public ScriptedDispatch Dispatch { get; set; } = null!;

        /// <summary>
        /// Gets or sets the name of the message whose sends all fail.
        /// </summary>
        public string? AlwaysFails { get; set; }

        /// <summary>
        /// Runs when a pass has ended, before the dispatcher goes on.
        /// </summary>
        public Func<Task>? AfterPass { get; set; }

        /// <summary>
        /// Gets the number of passes of the dispatcher that have ended.
        /// </summary>
        public int Passes => Volatile.Read(ref _passes);

        public void Start()
            => _processing = _provider
                .GetRequiredService<ScheduledMessageDispatcher>()
                .ProcessAsync(_cancellation.Token);

        public string Record(DispatchAttempt attempt)
        {
            var message = JsonSerializer.Deserialize<ClockEvent>(
                attempt.Envelope.Body.Span,
                JsonSerializerOptions.Web)!;

            _attempts.Writer.TryWrite(
                new Attempt(message.Name, attempt.Number, Clock.GetUtcNow(), Passes));

            return message.Name;
        }

        public Task<Attempt> NextAttemptAsync() => ReadAsync(_attempts);

        public Task<Wait> NextWaitAsync() => ReadAsync(Signal.Waits);

        public Task<string> NextUnroutableAsync() => ReadAsync(_logs.Entries);

        /// <summary>
        /// Writes a row without a signal.
        /// </summary>
        public Task<Guid> InsertAsync(
            string messageId,
            DateTimeOffset scheduledTime,
            string? destinationAddress = null,
            int delayedRetryCount = 0)
            => MessageRows.InsertScheduledAsync(
                ConnectionString,
                CreateEnvelope(messageId, destinationAddress, delayedRetryCount),
                scheduledTime,
                TestToken);

        public async Task PublishAsync(string name, DateTimeOffset scheduledTime)
        {
            await using var scope = _provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(
                new ClockEvent(name),
                new PublishOptions { ScheduledTime = scheduledTime },
                TestToken);
        }

        /// <summary>
        /// Leases every row for the duration, by the clock of the database.
        /// </summary>
        public async Task LeaseAsync(TimeSpan duration)
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """UPDATE "scheduled_messages" SET "leased_until" = NOW() + @duration;""";
            command.Parameters.AddWithValue("@duration", duration);
            await command.ExecuteNonQueryAsync(TestToken);
        }

        /// <summary>
        /// Reads the due time of the row and the seconds its lease still runs.
        /// </summary>
        public async Task<(DateTime ScheduledTime, object SecondsLeased)> ReadTimesAsync()
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT "scheduled_time",
                    EXTRACT(EPOCH FROM "leased_until" - NOW())::double precision
                FROM "scheduled_messages";
                """;
            await using var reader = await command.ExecuteReaderAsync(TestToken);
            await reader.ReadAsync(TestToken);

            return (reader.GetDateTime(0), reader.GetValue(1));
        }

        public async Task<object?> ExecuteAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;

            return await command.ExecuteScalarAsync(TestToken);
        }

        public async ValueTask DisposeAsync()
        {
            await _cancellation.CancelAsync();
            await _processing.WaitAsync(s_timeout, TestToken);
            _cancellation.Dispose();
            await _provider.DisposeAsync();
        }

        private static Task<T> ReadAsync<T>(Channel<T> channel)
            => channel.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        private MessageEnvelope CreateEnvelope(
            string messageId,
            string? destinationAddress,
            int delayedRetryCount)
        {
            var runtime = _provider.GetRequiredService<IMessagingRuntime>();
            var type = runtime.GetMessageType(typeof(ClockEvent));
            var headers = new Headers();

            if (delayedRetryCount > 0)
            {
                headers.Set(MessageHeaders.Retry.DelayedRetryCount.Key, delayedRetryCount);
            }

            return new MessageEnvelope
            {
                MessageId = messageId,
                MessageType = type.Identity,
                ContentType = MessageContentType.Json.Value,
                DestinationAddress =
                    destinationAddress ?? runtime.GetPublishEndpoint(type).Address.ToString(),
                Headers = headers,
                Body = JsonSerializer.SerializeToUtf8Bytes(new ClockEvent(messageId))
            };
        }

        private async Task<NpgsqlConnection> OpenAsync()
        {
            var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(TestToken);
            return connection;
        }
    }

    /// <summary>
    /// The scheduler signal of the bus, which tells when the dispatcher waits on it and lets a test
    /// act before it does.
    /// </summary>
    private sealed class ProbeSignal(TimeProvider clock) : ISchedulerSignal, IDisposable
    {
        private readonly MessageBusSchedulerSignal _signal = new(clock);

        public Channel<Wait> Waits { get; } = Channel.CreateUnbounded<Wait>();

        /// <summary>
        /// Runs once, before the next wait begins.
        /// </summary>
        public Func<Task>? BeforeNextWait { get; set; }

        public void Notify(DateTimeOffset scheduledTime) => _signal.Notify(scheduledTime);

        // A wait for a time that has come returns at once and takes a signal that is pending.
        public Task TakePendingSignalAsync(CancellationToken cancellationToken)
            => _signal.WaitUntilAsync(DateTimeOffset.MinValue, cancellationToken);

        public async Task WaitUntilAsync(
            DateTimeOffset wakeTime,
            CancellationToken cancellationToken)
        {
            if (BeforeNextWait is { } action)
            {
                BeforeNextWait = null;
                await action();
            }

            var wait = _signal.WaitUntilAsync(wakeTime, cancellationToken);
            Waits.Writer.TryWrite(new Wait(wakeTime, wait, Stopwatch.GetTimestamp()));
            await wait;
        }

        public void Dispose() => _signal.Dispose();
    }

    // Reports each entry the dispatcher logs for a message that no transport can take, and the
    // entry for a message that failed repeatedly.
    private sealed class UnroutableLogs : ILoggerProvider, ILogger
    {
        public Channel<string> Entries { get; } = Channel.CreateUnbounded<string>();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name
                is nameof(SchedulerLogs.CouldNotDetermineScheduledMessageDestination)
                    or nameof(SchedulerLogs.ScheduledMessageFailedRepeatedly))
            {
                Entries.Writer.TryWrite(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }

    // One attempt to send a message: the time of the host and the passes that had ended before it.
    private sealed record Attempt(string Name, int Number, DateTimeOffset Time, int Passes);

    // One wait on the signal, whose task completes when the dispatcher no longer waits on it.
    private sealed record Wait(DateTimeOffset WakeTime, Task Task, long Started);
}
