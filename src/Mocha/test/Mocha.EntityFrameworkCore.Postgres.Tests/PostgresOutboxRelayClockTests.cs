using System.Data;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

/// <summary>
/// The relay on a host clock that is years away from the clock of the database.
/// </summary>
public sealed class PostgresOutboxRelayClockTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_pollingInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan s_retryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_heldInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_millisecond = TimeSpan.FromMilliseconds(1);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_WriteTheTimeOfTheHost_When_RowIsInserted()
    {
        // arrange
        // No relay runs, so the row stays.
        await using var relay = await CreateRelayAsync(StartOf(2050));
        await using var scope = relay.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(new ClockEvent("pending"), TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        var row = await db.Set<OutboxMessage>().AsNoTracking().SingleAsync(TestToken);
        // The database stores whole microseconds.
        Assert.Equal(StartOf(2050).UtcDateTime.AddTicks(-5), row.CreatedAt);
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_SendCommittedMessage_When_ClockStandsStill(int year)
    {
        // arrange
        await using var relay = await CreateRelayAsync(StartOf(year));
        await relay.StartAsync();
        await using var scope = relay.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(new ClockEvent("pending"), TestToken);
        await transaction.CommitAsync(TestToken);
        var outcome = await relay.NextOutcomeAsync();

        // assert
        Assert.Equal(MessageDeliveryKind.OutboxRelayed, outcome.Kind);
        Assert.Equal(StartOf(year), relay.Clock.GetUtcNow());
    }

    [Theory]
    [InlineData(1990)]
    [InlineData(2050)]
    public async Task ProcessAsync_Should_RetryAtTheDueTime_When_SendFails(int year)
    {
        // arrange
        // The due time has a fraction of a microsecond, which the database cannot store.
        await using var relay = await CreateRelayAsync(StartOf(year), failFirstSend: true);
        var transactionId = Guid.NewGuid();
        await relay.InsertAsync("A", transactionId);
        await relay.StartAsync();
        var failed = await relay.NextOutcomeAsync();
        await relay.PassesEndedAsync(2);
        relay.Clock.Advance(s_retryDelay - s_millisecond);
        relay.Signal.Set();
        await relay.PassesEndedAsync(1);
        var attemptsBeforeDueTime = relay.Dispatch.AttemptsOf("A");

        // act
        relay.Clock.Advance(s_millisecond);
        var outcome = await relay.NextOutcomeAsync();

        // assert
        Assert.Equal(
            (ParkedDeliveryKind.OutboxRelay, StartOf(year) + s_retryDelay, transactionId),
            (failed.Parked, failed.DueTime, failed.TransactionId));
        Assert.Equal(1, attemptsBeforeDueTime);
        Assert.Equal(MessageDeliveryKind.OutboxRelayed, outcome.Kind);
        Assert.Equal(failed.DueTime, relay.Clock.GetUtcNow());
    }

    [Fact]
    public async Task ProcessAsync_Should_SendUnsignaledMessage_When_ClockMovesByPollingInterval()
    {
        // arrange
        await using var relay = await CreateRelayAsync(StartOf(2050));
        await relay.StartAsync();
        // The first pass saw an empty outbox, so only a later poll can find the next row.
        await relay.PassesEndedAsync(1);
        await relay.InsertAsync("A");
        var attemptsBeforePoll = relay.Dispatch.AttemptsOf("A");

        // act
        relay.Clock.Advance(s_pollingInterval);
        var outcome = await relay.NextOutcomeAsync();

        // assert
        Assert.Equal(0, attemptsBeforePoll);
        Assert.Equal(MessageDeliveryKind.OutboxRelayed, outcome.Kind);
        Assert.Equal(["A"], relay.Dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_RetryAtOnce_When_DueTimeComesBeforeTimerIsArmed()
    {
        // arrange
        await using var relay = await CreateRelayAsync(StartOf(2050));
        var id = await relay.InsertAsync("A");
        // Another instance stored the retry, so the first pass claims nothing and arms the timer.
        await relay.SetRetryAsync(id, StartOf(2050) + s_retryDelay);
        relay.Clock.OnArm = delay =>
        {
            relay.Clock.OnArm = null;
            relay.Clock.Advance(delay);
            return delay;
        };

        // act
        await relay.StartAsync();
        var outcome = await relay.NextOutcomeAsync();

        // assert
        Assert.Equal(MessageDeliveryKind.OutboxRelayed, outcome.Kind);
    }

    [Fact]
    public async Task ProcessAsync_Should_RetryAtTheDueTime_When_ClockMovesBeforeTimerIsArmed()
    {
        // arrange
        await using var relay = await CreateRelayAsync(StartOf(2050));
        var id = await relay.InsertAsync("A");
        await relay.SetRetryAsync(id, StartOf(2050) + s_retryDelay);
        var moved = TimeSpan.FromSeconds(3);
        relay.Clock.OnArm = delay =>
        {
            relay.Clock.OnArm = null;
            relay.Clock.Advance(moved);
            return delay;
        };
        await relay.StartAsync();
        var first = await relay.NextArmedDelayAsync();
        var second = await relay.NextArmedDelayAsync();

        // act
        relay.Clock.Advance(s_retryDelay - moved);
        var outcome = await relay.NextOutcomeAsync();

        // assert
        Assert.Equal(moved, first - second);
        Assert.Equal(MessageDeliveryKind.OutboxRelayed, outcome.Kind);
    }

    [Fact]
    public async Task ProcessAsync_Should_ArmThePollAgain_When_TimerFiresEarly()
    {
        // arrange
        await using var relay = await CreateRelayAsync(StartOf(2050), failFirstSend: true);
        await relay.InsertAsync("A");
        // The system clock can fire a timer a little before its time.
        relay.Clock.OnArm = delay =>
        {
            relay.Clock.OnArm = null;
            return delay - s_millisecond;
        };
        await relay.StartAsync();
        await relay.NextArmedDelayAsync();
        relay.Clock.Advance(s_retryDelay - s_millisecond);
        var armedAgain = await relay.NextArmedDelayAsync();

        // act
        relay.Clock.Advance(s_millisecond);
        var failed = await relay.NextOutcomeAsync();
        var retried = await relay.NextOutcomeAsync();

        // assert
        // The armed time is cut to whole microseconds.
        Assert.InRange(armedAgain, TimeSpan.Zero, s_millisecond);
        Assert.Equal(
            (MessageDeliveryKind.OutboxRelayFailed, MessageDeliveryKind.OutboxRelayed),
            (failed.Kind, retried.Kind));
    }

    [Fact]
    public async Task ProcessAsync_Should_PollAfterHeldInterval_When_DueRowIsHeld()
    {
        // arrange
        await using var relay = await CreateRelayAsync(StartOf(2050));
        var id = await relay.InsertAsync("A");
        await using var holder = await relay.HoldAsync(id);
        await relay.StartAsync();
        var first = await relay.NextArmedDelayAsync();

        // act
        relay.Clock.Advance(s_heldInterval);
        var second = await relay.NextArmedDelayAsync();

        // assert
        Assert.Equal((s_heldInterval, s_heldInterval), (first, second));
    }

    [Fact]
    public async Task ProcessAsync_Should_KeepTheEarlierPoll_When_ALaterPollTimeFollows()
    {
        // arrange
        await using var relay = await CreateRelayAsync(StartOf(2050), failFirstSend: true);
        await relay.InsertAsync("A");
        await relay.StartAsync();
        await relay.NextOutcomeAsync();
        await relay.PassesEndedAsync(2);
        // A held row that is due makes the next pass ask for a poll after the due time of A.
        relay.Clock.Advance(s_retryDelay - s_heldInterval / 2);
        var id = await relay.InsertAsync("B");
        await using var holder = await relay.HoldAsync(id);
        // The second pass ends after the first one has asked for its poll.
        relay.Signal.Set();
        await relay.PassesEndedAsync(1);
        relay.Signal.Set();
        await relay.PassesEndedAsync(1);

        // act
        relay.Clock.Advance(s_heldInterval / 2);
        var outcome = await relay.NextOutcomeAsync();

        // assert
        Assert.Equal(MessageDeliveryKind.OutboxRelayed, outcome.Kind);
        Assert.Equal(["A"], relay.Dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_RetryRow_When_ClockPassesItsDueTimeDuringThePass()
    {
        // arrange
        await using var relay = await CreateRelayAsync(StartOf(2050));
        await relay.StartAsync();
        await relay.PassesEndedAsync(1);
        // Another instance stored the retry, so no timer of this one is armed for it.
        var id = await relay.InsertAsync("A");
        await relay.SetRetryAsync(id, StartOf(2050) + s_heldInterval);
        // The clock moves right after the pass has read the time of its claim.
        relay.Clock.OnNextRead(() => relay.Clock.Advance(s_retryDelay));

        // act
        relay.Signal.Set();
        var outcome = await relay.NextOutcomeAsync();

        // assert
        Assert.Equal(MessageDeliveryKind.OutboxRelayed, outcome.Kind);
    }

    private static DateTimeOffset StartOf(int year)
        => new DateTimeOffset(year, 1, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_565);

    private async Task<Relay> CreateRelayAsync(DateTimeOffset start, bool failFirstSend = false)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var clock = new ProbeClock(start, s_pollingInterval);
        var signal = new ManualSignal();
        var reports = new Reports();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddKeyedSingleton<IOutboxSignal>(typeof(TestDbContext), signal);
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresOutbox(options =>
        {
            options.PollingInterval = s_pollingInterval;
            // One worker, so a pass that ends tells that the passes before it are done.
            options.MaxConcurrency = 1;
        }));
        builder.AddDiagnosticEventListener(reports);
        builder.AddInMemory(t =>
        {
            t.DeclareQueue("clock");
            t.DispatchEndpoint("clock").ToQueue("clock").Publish<ClockEvent>();
        });

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);
        var dispatch = new ScriptedDispatch(attempt => failFirstSend && attempt.Number == 1
            ? throw new InvalidOperationException("The broker is unreachable.")
            : attempt.SendAsync());
        dispatch.InterceptPublishEndpoint<ClockEvent>(runtime);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestDbContext>()
            .Database.EnsureCreatedAsync(TestToken);

        return new Relay(connectionString, provider, clock, signal, dispatch, reports);
    }

    public sealed record ClockEvent(string Name);

    private sealed class Relay : IAsyncDisposable
    {
        private readonly string _connectionString;
        private readonly ServiceProvider _provider;
        private readonly Reports _reports;
        private readonly Channel<bool> _passes = Channel.CreateUnbounded<bool>();
        private MessagingTestHost? _host;

        public Relay(
            string connectionString,
            ServiceProvider provider,
            ProbeClock clock,
            ManualSignal signal,
            ScriptedDispatch dispatch,
            Reports reports)
        {
            _connectionString = connectionString;
            _provider = provider;
            _reports = reports;
            Clock = clock;
            Signal = signal;
            Dispatch = dispatch;

            // A pass of the relay ends when it closes its connection.
            var options = provider
                .GetRequiredService<IOptionsMonitor<PostgresMessageOutboxOptions>>()
                .Get(typeof(TestDbContext).FullName);
            var createConnection = options.CreateConnection;
            options.CreateConnection = services =>
            {
                var connection = createConnection(services);
                connection.StateChange += (_, args) =>
                {
                    if (args.CurrentState == ConnectionState.Closed)
                    {
                        _passes.Writer.TryWrite(true);
                    }
                };
                return connection;
            };
        }

        public ProbeClock Clock { get; }

        public ManualSignal Signal { get; }

        public ScriptedDispatch Dispatch { get; }

        public IServiceProvider Services => _provider;

        public async Task StartAsync()
            => _host = await MessagingTestHost.StartAsync(_provider, TestToken);

        public async Task PassesEndedAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                await _passes.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);
            }
        }

        public Task<MessageDeliveryEvent> NextOutcomeAsync()
            => _reports.Outcomes.Reader.ReadAsync(TestToken).AsTask()
                .WaitAsync(s_timeout, TestToken);

        public Task<TimeSpan> NextArmedDelayAsync()
            => Clock.Armed.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        /// <summary>
        /// Writes a row that was never sent, without a signal.
        /// </summary>
        public Task<Guid> InsertAsync(string messageId, Guid? transactionId = null)
        {
            var runtime = _provider.GetRequiredService<IMessagingRuntime>();
            var type = runtime.GetMessageType(typeof(ClockEvent));
            var envelope = new MessageEnvelope
            {
                MessageId = messageId,
                MessageType = type.Identity,
                ContentType = MessageContentType.Json.Value,
                DestinationAddress = runtime.GetPublishEndpoint(type).Address.ToString(),
                Body = JsonSerializer.SerializeToUtf8Bytes(new ClockEvent(messageId))
            };

            return MessageRows.InsertOutboxAsync(
                _connectionString,
                envelope,
                transactionId,
                timesSent: 0,
                dueIn: TimeSpan.Zero,
                TestToken);
        }

        /// <summary>
        /// Turns the row into one that failed and is due at <paramref name="dueTime"/>.
        /// </summary>
        public async Task SetRetryAsync(Guid id, DateTimeOffset dueTime)
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                UPDATE "outbox_messages" SET "times_sent" = 1, "created_at" = @dueTime
                WHERE "id" = @id;
                """;
            command.Parameters.AddTimestamp("@dueTime", dueTime);
            command.Parameters.AddWithValue("@id", id);
            await command.ExecuteNonQueryAsync(TestToken);
        }

        /// <summary>
        /// Locks the row like an instance that sends it, until the connection is disposed.
        /// </summary>
        public async Task<NpgsqlConnection> HoldAsync(Guid id)
        {
            var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """BEGIN; SELECT 1 FROM "outbox_messages" WHERE "id" = @id FOR UPDATE;""";
            command.Parameters.AddWithValue("@id", id);
            await command.ExecuteNonQueryAsync(TestToken);

            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            if (_host is null)
            {
                await _provider.DisposeAsync();
            }
            else
            {
                await _host.DisposeAsync();
            }
        }

        private async Task<NpgsqlConnection> OpenAsync()
        {
            var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(TestToken);
            return connection;
        }
    }

    private sealed class Reports : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public Channel<MessageDeliveryEvent> Outcomes { get; } =
            Channel.CreateUnbounded<MessageDeliveryEvent>();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind
                is MessageDeliveryKind.OutboxRelayed or MessageDeliveryKind.OutboxRelayFailed)
            {
                Outcomes.Writer.TryWrite(delivery);
            }
        }
    }

    // Only a test and a commit set it, so the passes of the relay can be counted.
    private sealed class ManualSignal : IOutboxSignal
    {
        private readonly SemaphoreSlim _signals = new(0);

        public void Set() => _signals.Release();

        public Task WaitAsync(CancellationToken cancellationToken)
            => _signals.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// A fake clock that tells how the poll timer of the relay is armed and that lets a test act
    /// around it.
    /// </summary>
    private sealed class ProbeClock(DateTimeOffset start, TimeSpan pollingInterval)
        : FakeTimeProvider(start)
    {
        private Action? _onRead;

        public Channel<TimeSpan> Armed { get; } = Channel.CreateUnbounded<TimeSpan>();

        /// <summary>
        /// Runs before the poll timer is armed and returns the delay to arm it with.
        /// </summary>
        public Func<TimeSpan, TimeSpan>? OnArm { get; set; }

        /// <summary>
        /// Runs <paramref name="action"/> once, after the next read of the time.
        /// </summary>
        public void OnNextRead(Action action) => _onRead = action;

        public override DateTimeOffset GetUtcNow()
        {
            var now = base.GetUtcNow();
            Interlocked.Exchange(ref _onRead, null)?.Invoke();
            return now;
        }

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);

            return period == pollingInterval ? new ProbeTimer(this, timer) : timer;
        }

        private sealed class ProbeTimer(ProbeClock clock, ITimer timer) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                var changed = timer.Change(clock.OnArm?.Invoke(dueTime) ?? dueTime, period);
                clock.Armed.Writer.TryWrite(dueTime);
                return changed;
            }

            public void Dispose() => timer.Dispose();

            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }
}
