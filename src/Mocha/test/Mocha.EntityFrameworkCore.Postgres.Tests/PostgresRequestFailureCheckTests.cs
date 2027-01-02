using System.Data.Common;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Events;
using Mocha.Inbox;
using Mocha.Outbox;
using Mocha.Transport.InMemory;
using Mocha.Transport.Postgres;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresRequestFailureCheckTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_noDeliveryTimeout = TimeSpan.FromMilliseconds(500);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RequestAsync_Should_UndoTheHandlerAndKeepClaimAndReply_When_ACheckReportsAFailure()
    {
        // arrange
        await using var app = await StartAsync(new Setup());

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        await ReadAsync(app.Recorder.Deliveries);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Empty(await app.ReadOrdersAsync());
        Assert.Equal(1, await app.CountClaimsAsync());
        Assert.Equal(0, await MessageRows.CountOutboxAsync(app.ConnectionString, TestToken));
        Assert.False(await HasDeliveryAsync(app.Recorder.Events));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestAsync_Should_RollBackAndReply_When_UserMiddlewareSharesTheReplyKey(
        bool registerOnHandler)
    {
        // arrange
        var middleware = new ConsumerMiddlewareConfiguration(static (_, next) => next, "Reply");
        var setup = new Setup { UseOutbox = true };
        if (registerOnHandler)
        {
            setup = setup with { ConfigureRequestHandler = descriptor => descriptor.UseConsumer(middleware) };
        }

        await using var app = await StartAsync(setup, builder =>
        {
            if (!registerOnHandler)
            {
                builder.ConfigureMessageBus(bus => bus.UseConsume(middleware));
            }
        });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        await ReadAsync(app.Recorder.Deliveries);
        var orders = await app.ReadOrdersAsync();
        var outboxCount = await MessageRows.CountOutboxAsync(app.ConnectionString, TestToken);
        var eventDelivered = await HasDeliveryAsync(app.Recorder.Events);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Empty(orders);
        Assert.Equal(0, outboxCount);
        Assert.False(eventDelivered);
    }

    [Fact]
    public async Task RequestAsync_Should_DiscardTheScheduledOutboxMessage_When_TheHandlerRejects()
    {
        // arrange
        var transportConnection = await fixture.CreateDatabaseAsync();
        await using var app = await StartAsync(new Setup { TransportConnection = transportConnection });
        var scheduledTime = DateTimeOffset.UtcNow.AddHours(1);

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject, scheduledTime));
        await ReadAsync(app.Recorder.Deliveries);
        var outboxCount = await MessageRows.CountOutboxAsync(app.ConnectionString, TestToken);
        var scheduledCount = await CountAsync(
            transportConnection,
            "SELECT count(*) FROM mocha_message WHERE scheduled_time > now()");

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal(0, outboxCount);
        Assert.Equal(0, scheduledCount);
    }

    [Fact]
    public async Task RequestAsync_Should_SkipADuplicate_When_TheFirstDeliveryWasRejected()
    {
        // arrange
        const string messageId = "same-request";
        await using var app = await StartAsync(new Setup { UseOutbox = false, RequestMessageId = messageId });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        var firstDelivery = await ReadAsync(app.Recorder.Deliveries);
        await app.SendAsync(new StoreOrder(2, HandlerBehavior.Accept));
        var secondDelivery = await ReadAsync(app.Recorder.Deliveries);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal(messageId, firstDelivery.MessageId);
        Assert.Equal(messageId, secondDelivery.MessageId);
        Assert.Equal(1, app.Recorder.HandlerRuns);
        Assert.Empty(await app.ReadOrdersAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_RunADuplicate_When_TheFirstDeliveryThrew()
    {
        // arrange
        const string messageId = "same-request";
        await using var app = await StartAsync(new Setup { UseOutbox = false, RequestMessageId = messageId });

        // act
        await Assert.ThrowsAsync<RemoteErrorException>(
            () => app.RequestAsync(new StoreOrder(1, HandlerBehavior.Throw)));
        var firstDelivery = await ReadAsync(app.Recorder.Deliveries);
        await app.SendAsync(new StoreOrder(2, HandlerBehavior.Accept));
        var secondDelivery = await ReadAsync(app.Recorder.Deliveries);
        var orders = await app.ReadOrdersAsync();

        // assert
        Assert.Equal(messageId, firstDelivery.MessageId);
        Assert.Equal(messageId, secondDelivery.MessageId);
        Assert.Equal(2, app.Recorder.HandlerRuns);
        Assert.Equal([2], orders);
    }

    [Fact]
    public async Task RequestAsync_Should_NotSavePendingChanges_When_AMiddlewareSavesAfterARejection()
    {
        // arrange
        await using var app = await StartAsync(new Setup { SaveAroundHandler = true });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.RejectPending));
        await ReadAsync(app.Recorder.Deliveries);
        var orders = await app.ReadOrdersAsync();

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal([10, 20], orders);
        Assert.False(await HasDeliveryAsync(app.Recorder.Events));
    }

    [Fact]
    public async Task RequestAsync_Should_KeepChangesSavedByHandlerMiddleware_When_TheHandlerRejects()
    {
        // arrange
        await using var app = await StartAsync(new Setup
        {
            ConfigureRequestHandler = descriptor => descriptor.UseConsumer(new ConsumerMiddlewareConfiguration(
                static (_, next) => async context =>
                {
                    var db = context.Services.GetRequiredService<OrderContext>();
                    db.Orders.Add(new Order { Id = 10 });
                    await db.SaveChangesAsync(context.CancellationToken);
                    await next(context);
                },
                "SaveBeforeHandler"))
        });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        await ReadAsync(app.Recorder.Deliveries);
        var orders = await app.ReadOrdersAsync();

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal([10], orders);
    }

    [Fact]
    public async Task RequestAsync_Should_Reply_When_TheHandlerRejectsAfterAFailedStatement()
    {
        // arrange
        await using var app = await StartAsync(new Setup());

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.RejectAbortedTransaction));

        // assert
        Assert.Equal(new OrderOutcome(false, "unique violation"), response);
        Assert.Empty(await app.ReadOrdersAsync());
        Assert.Equal(1, await app.CountClaimsAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_RunTheHandlerOnce_When_ItRejectsWithRetriesConfigured()
    {
        // arrange
        await using var app = await StartAsync(new Setup { Retry = true });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        await ReadAsync(app.Recorder.Deliveries);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal(1, app.Recorder.HandlerRuns);
        Assert.Empty(await app.ReadOrdersAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_ReplyOnce_When_TheCommitOfARejectionFailsOnce()
    {
        // arrange
        var interceptor = new FailFirstCommit();
        await using var app = await StartAsync(new Setup { Retry = true, CommitInterceptor = interceptor });
        interceptor.Arm();

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        var received = await ReadAsync(app.Recorder.Replies);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal(response, received);
        Assert.False(await HasDeliveryAsync(app.Recorder.Replies));
        Assert.Equal(2, app.Recorder.HandlerRuns);
        Assert.Empty(await app.ReadOrdersAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_UndoEveryContext_When_SeveralHaveTransactions()
    {
        // arrange
        await using var app = await StartAsync(new Setup { UseSecondContext = true });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        await ReadAsync(app.Recorder.Deliveries);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Empty(await app.ReadOrdersAsync());
        Assert.Empty(await app.ReadSecondaryOrdersAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_UndoTheData_When_NoOutboxIsConfigured()
    {
        // arrange
        await using var app = await StartAsync(new Setup { UseOutbox = false });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        var emitted = await ReadAsync(app.Recorder.Events);
        await ReadAsync(app.Recorder.Deliveries);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal(new OrderEvent("published"), emitted);
        Assert.Empty(await app.ReadOrdersAsync());
        Assert.Equal(1, await app.CountClaimsAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_KeepTheChanges_When_TheContextHasNoTransaction()
    {
        // arrange
        await using var app = await StartAsync(new Setup { UseOutbox = false, UseTransaction = false });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        var orders = await app.ReadOrdersAsync();

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal([1], orders);
    }

    [Fact]
    public async Task SendAsync_Should_UndoTheHandler_When_NobodyWaitsForAReply()
    {
        // arrange
        await using var app = await StartAsync(new Setup { UseOutbox = false });

        // act
        await app.SendAsync(new StoreOrder(1, HandlerBehavior.Reject));
        var delivery = await ReadAsync(app.Recorder.Deliveries);

        // assert
        Assert.False(delivery.HasReplyAddress);
        Assert.Null(delivery.Exception);
        Assert.Equal(1, app.Recorder.HandlerRuns);
        Assert.Empty(await app.ReadOrdersAsync());
        Assert.Equal(1, await app.CountClaimsAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_RemoveTheMessage_When_ThePostgresTransportDeliversARejection()
    {
        // arrange
        var transportConnection = await fixture.CreateDatabaseAsync();
        await using var app = await StartAsync(new Setup { TransportConnection = transportConnection });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        await PollUntilEmptyAsync(transportConnection);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal(0, await CountMessagesAsync(transportConnection));
        Assert.Equal(1, app.Recorder.HandlerRuns);
        Assert.Empty(await app.ReadOrdersAsync());
        Assert.Equal(1, await app.CountClaimsAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_FailBeforeTheHandler_When_TheProviderHasNoSavepoints()
    {
        // arrange
        var recorder = new Recorder();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(recorder);
        services.AddDbContext<MemoryOrderContext>(options => options
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<MemoryOrderContext>(ef => ef.UseTransaction());
        builder.AddRequestHandler<MemoryOrderHandler>();
        builder.ConfigureMessageBus(bus => bus.UseConsume(
            RecordDelivery(recorder), before: "EntityFrameworkTransaction"));
        AddFailureCheck(builder);
        builder.AddInMemory();
        var provider = services.BuildServiceProvider(validateScopes: true);
        await using var host = await MessagingTestHost.StartAsync(provider, TestToken);
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var error = await Assert.ThrowsAsync<RemoteErrorException>(() => bus
            .RequestAsync(new MemoryOrder(), TestToken).AsTask().WaitAsync(s_timeout, TestToken));
        var delivery = await ReadAsync(recorder.Deliveries);

        // assert
        Assert.Equal(0, recorder.HandlerRuns);
        Assert.Equal(
            "The message faulted with an exception of type 'System.InvalidOperationException'",
            error.ErrorMessage);
        var unsupported = Assert.IsType<InvalidOperationException>(delivery.Exception);
        Assert.Equal(
            $"The transaction of '{typeof(MemoryOrderContext).FullName}' does not support savepoints, so the message "
            + "bus cannot undo the changes of a request handler that returns a failure. "
            + "Remove AddFailureCheck or UseTransaction, or use a provider with savepoints.",
            unsupported.Message);
    }

    [Fact]
    public async Task RequestAsync_Should_Commit_When_TheResponseIsASuccess()
    {
        // arrange
        await using var app = await StartAsync(new Setup());

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Accept));
        var firstEvent = await ReadAsync(app.Recorder.Events);
        var secondEvent = await ReadAsync(app.Recorder.Events);
        await ReadAsync(app.Recorder.Deliveries);
        var orders = await app.ReadOrdersAsync();

        // assert
        Assert.Equal(new OrderOutcome(true, "accepted"), response);
        Assert.Equal([1], orders);
        Assert.Equal(1, await app.CountClaimsAsync());
        Assert.Equal(["published", "staged"], new[] { firstEvent.Source, secondEvent.Source }.Order());
    }

    [Fact]
    public async Task RequestAsync_Should_Commit_When_TheResponseIsARejectionWithoutACheck()
    {
        // arrange
        await using var app = await StartAsync(new Setup { RegisterCheck = false });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        var firstEvent = await ReadAsync(app.Recorder.Events);
        var secondEvent = await ReadAsync(app.Recorder.Events);
        await ReadAsync(app.Recorder.Deliveries);
        var orders = await app.ReadOrdersAsync();

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal([1], orders);
        Assert.Equal(1, await app.CountClaimsAsync());
        Assert.Equal(["published", "staged"], new[] { firstEvent.Source, secondEvent.Source }.Order());
    }

    [Fact]
    public async Task RequestAsync_Should_RollBackAndFault_When_ACheckThrows()
    {
        // arrange
        var expected = new InvalidOperationException("Failure check threw.");
        await using var app = await StartAsync(new Setup { Check = _ => throw expected });

        // act
        await Assert.ThrowsAsync<RemoteErrorException>(
            () => app.RequestAsync(new StoreOrder(1, HandlerBehavior.Accept)));
        var delivery = await ReadAsync(app.Recorder.Deliveries);

        // assert
        Assert.Same(expected, delivery.Exception);
        Assert.Empty(await app.ReadOrdersAsync());
        Assert.Equal(0, await app.CountClaimsAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_Succeed_When_TheProviderHasNoSavepointsAndNoCheckApplies()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Recorder>();
        services.AddDbContext<MemoryOrderContext>(options => options
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<MemoryOrderContext>(ef => ef.UseTransaction());
        builder.AddRequestHandler<MemoryOrderHandler>();
        builder.AddFailureCheck<int>(static _ => true);
        builder.AddInMemory();
        await using var host = await MessagingTestHost.StartAsync(services.BuildServiceProvider(), TestToken);
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(new MemoryOrder(), TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
    }

    [Fact]
    public async Task RequestAsync_Should_NotCreateASavepoint_When_NoCheckApplies()
    {
        // arrange
        var counter = new SavepointCounter();
        await using var app = await StartAsync(
            new Setup { RegisterCheck = false, SavepointCounter = counter },
            static builder => builder.AddFailureCheck<int>(static _ => true));

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        var orders = await app.ReadOrdersAsync();

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal([1], orders);
        Assert.Equal(0, counter.CountAtHandlerStart);
    }

    [Fact]
    public async Task RequestAsync_Should_CreateASavepoint_When_ACheckCanApply()
    {
        // arrange
        var counter = new SavepointCounter();
        await using var app = await StartAsync(new Setup { SavepointCounter = counter });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Equal(1, counter.CountAtHandlerStart);
        Assert.Empty(await app.ReadOrdersAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_CommitWithoutCreatingASavepoint_When_TheBusHasFailureChecks()
    {
        // arrange
        var counter = new SavepointCounter();
        await using var app = await StartAsync(
            new Setup { UseOutbox = false, SavepointCounter = counter },
            static builder => builder.AddEventHandler<PersistOrderHandler>());

        // act
        await app.PublishAsync(new PersistOrder(1));
        await ReadAsync(app.Recorder.Deliveries);
        var orders = await app.ReadOrdersAsync();

        // assert
        Assert.Equal([1], orders);
        Assert.Equal(0, counter.CountAtHandlerStart);
    }

    [Fact]
    public async Task RequestAsync_Should_RollBackAndFault_When_TheResponseIsNull()
    {
        // arrange
        await using var app = await StartAsync(new Setup());

        // act
        await Assert.ThrowsAsync<RemoteErrorException>(
            () => app.RequestAsync(new StoreOrder(1, HandlerBehavior.ReturnNull)));
        var delivery = await ReadAsync(app.Recorder.Deliveries);

        // assert
        var error = Assert.IsType<InvalidOperationException>(delivery.Exception);
        Assert.Equal("Response is null.", error.Message);
        Assert.Empty(await app.ReadOrdersAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_RollBack_When_ACheckRejectsAStructResponse()
    {
        // arrange
        await using var app = await StartAsync(new Setup(), static builder => builder
            .AddRequestHandler<StoreOrderWithStatusHandler>()
            .AddFailureCheck<OrderStatus>(static response => !response.Success));

        // act
        var response = await app.RequestAsync(new StoreOrderWithStatus(1));

        // assert
        Assert.Equal(new OrderStatus(false), response);
        Assert.Empty(await app.ReadOrdersAsync());
    }

    [Fact]
    public async Task RequestAsync_Should_RollBackAndReply_When_ACheckRejectsTheDerivedResponse()
    {
        // arrange
        await using var app = await StartAsync(new Setup { RegisterCheck = false }, static builder => builder
            .AddRequestHandler<StoreOrderWithResultHandler>()
            .AddMessage<RejectedOrder>()
            .AddFailureCheck<RejectedOrder>(static _ => true));

        // act
        var response = await app.RequestAsync(new StoreOrderWithResult(1));

        // assert
        var rejection = Assert.IsType<RejectedOrder>(response);
        Assert.Equal(1, rejection.OrderId);
        Assert.Empty(await app.ReadOrdersAsync());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task RequestAsync_Should_UndoOnlyTransactionalChanges_When_TheHandlerWritesToTwoContexts(
        bool secondContextFirst,
        bool useSecondTransaction)
    {
        // arrange
        await using var app = await StartAsync(new Setup
        {
            UseSecondContext = true,
            SecondContextFirst = secondContextFirst,
            UseSecondTransaction = useSecondTransaction,
            Check = static response => !response.Success
        });

        // act
        var response = await app.RequestAsync(new StoreOrder(1, HandlerBehavior.Reject));
        await ReadAsync(app.Recorder.Deliveries);
        var secondOrders = await app.ReadSecondaryOrdersAsync();

        // assert
        Assert.Equal(new OrderOutcome(false, "rejected"), response);
        Assert.Empty(await app.ReadOrdersAsync());
        Assert.Equal(useSecondTransaction ? [] : [1], secondOrders);
    }

    private static Task<T> ReadAsync<T>(Channel<T> channel)
        => channel.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);

    private static async Task<bool> HasDeliveryAsync<T>(Channel<T> channel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        timeout.CancelAfter(s_noDeliveryTimeout);
        try
        {
            return await channel.Reader.WaitToReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!TestToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task PollUntilEmptyAsync(string connectionString)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        timeout.CancelAfter(s_timeout);
        while (await CountMessagesAsync(connectionString) != 0)
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private static Task<long> CountMessagesAsync(string connectionString)
        => CountAsync(connectionString, "SELECT count(*) FROM mocha_message");

    private static async Task<long> CountAsync(string connectionString, string sql, string? consumer = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestToken);
        await using var command = new NpgsqlCommand(sql, connection);
        if (consumer is not null)
        {
            command.Parameters.AddWithValue("consumer", consumer);
        }

        return (long)(await command.ExecuteScalarAsync(TestToken))!;
    }

    private static void AddFailureCheck(IMessageBusHostBuilder builder)
        => builder.AddFailureCheck<IOrderOutcome>(static outcome => !outcome.Success);

    private static ConsumerMiddlewareConfiguration RecordDelivery(Recorder recorder)
        => new(
            (factory, next) =>
            {
                if (factory.Consumer is ReplyConsumer)
                {
                    return context =>
                    {
                        recorder.Replies.Writer.TryWrite(context.GetMessage()!);
                        return next(context);
                    };
                }

                if (factory.Consumer.Identity != typeof(StoreOrderHandler)
                    && factory.Consumer.Identity != typeof(MemoryOrderHandler)
                    && factory.Consumer.Identity != typeof(PersistOrderHandler))
                {
                    return next;
                }

                return async context =>
                {
                    var messageId = context.MessageId;
                    var hasReplyAddress = context.ResponseAddress is not null;
                    try
                    {
                        await next(context);
                    }
                    catch (Exception exception)
                    {
                        recorder.Deliveries.Writer.TryWrite(new Delivery(messageId, hasReplyAddress, exception));
                        throw;
                    }

                    recorder.Deliveries.Writer.TryWrite(new Delivery(messageId, hasReplyAddress, null));
                };
            },
            "RecordDelivery");

    private async Task<RunningBus> StartAsync(Setup setup, Action<IMessageBusHostBuilder>? configure = null)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new Recorder();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(recorder);
        if (setup.SavepointCounter is not null)
        {
            services.AddSingleton(setup.SavepointCounter);
        }

        services.AddDbContext<OrderContext>(options =>
        {
            options.UseTestNpgsql(connectionString);
            if (setup.CommitInterceptor is not null)
            {
                options.AddInterceptors(setup.CommitInterceptor);
            }

            if (setup.SavepointCounter is not null)
            {
                options.AddInterceptors(setup.SavepointCounter);
            }
        });

        if (setup.UseSecondContext)
        {
            var second = await fixture.CreateDatabaseAsync();
            services.AddDbContext<SecondaryOrderContext>(options => options.UseTestNpgsql(second));
        }

        var builder = services.AddMessageBus();
        var addSecondTransaction = setup.UseSecondContext && setup.UseSecondTransaction;
        if (addSecondTransaction && setup.SecondContextFirst)
        {
            builder.AddEntityFramework<SecondaryOrderContext>(ef => ef.UseTransaction());
        }

        builder.AddEntityFramework<OrderContext>(ef =>
        {
            if (setup.UseOutbox)
            {
                ef.UsePostgresOutbox();
            }

            if (setup.UseTransaction)
            {
                ef.UseTransaction().UsePostgresInbox();
            }
        });
        if (addSecondTransaction && !setup.SecondContextFirst)
        {
            builder.AddEntityFramework<SecondaryOrderContext>(ef => ef.UseTransaction());
        }

        builder.AddRequestHandler<StoreOrderHandler>(setup.ConfigureRequestHandler);
        builder.AddEventHandler<OrderEventHandler>();
        builder.ConfigureMessageBus(bus => bus.UseConsume(
            RecordDelivery(recorder), before: setup.UseTransaction ? "EntityFrameworkTransaction" : null));
        if (setup.Retry)
        {
            builder.AddResilience(policy => policy.On<TimeoutException>().Retry(2, TimeSpan.FromMilliseconds(10)));
        }

        if (setup.SaveAroundHandler)
        {
            builder.ConfigureMessageBus(bus => bus.UseConsume(new ConsumerMiddlewareConfiguration(
                static (factory, next) => factory.Consumer.Identity != typeof(StoreOrderHandler)
                    ? next
                    : async context =>
                    {
                        var db = context.Services.GetRequiredService<OrderContext>();
                        db.Orders.Add(new Order { Id = 10 });
                        await db.SaveChangesAsync(context.CancellationToken);
                        await next(context);
                        db.Orders.Add(new Order { Id = 20 });
                        await db.SaveChangesAsync(context.CancellationToken);
                    },
                "SaveAroundHandler")));
        }

        if (setup.RequestMessageId is { } messageId)
        {
            builder.ConfigureMessageBus(bus => bus.UseDispatch(new DispatchMiddlewareConfiguration(
                (_, next) => context =>
                {
                    if (context.Message is StoreOrder)
                    {
                        context.MessageId = messageId;
                    }

                    return next(context);
                },
                "SetRequestMessageId"), before: "Serialization"));
        }

        if (setup.Check is not null)
        {
            builder.AddFailureCheck(setup.Check);
        }
        else if (setup.RegisterCheck)
        {
            AddFailureCheck(builder);
        }

        configure?.Invoke(builder);

        if (setup.TransportConnection is { } transport)
        {
            builder.AddPostgres(descriptor => descriptor.ConnectionString(transport));
        }
        else
        {
            builder.AddInMemory();
        }

        var provider = services.BuildServiceProvider(validateScopes: true);
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderContext>().Database.EnsureCreatedAsync(TestToken);
            if (scope.ServiceProvider.GetService<SecondaryOrderContext>() is { } second)
            {
                await second.Database.EnsureCreatedAsync(TestToken);
            }
        }

        var host = await MessagingTestHost.StartAsync(provider, TestToken);
        return new RunningBus(host, connectionString, recorder);
    }

    private sealed record Setup
    {
        public bool RegisterCheck { get; init; } = true;
        public bool UseOutbox { get; init; } = true;
        public bool UseTransaction { get; init; } = true;
        public bool Retry { get; init; }
        public bool SaveAroundHandler { get; init; }
        public bool UseSecondContext { get; init; }
        public bool UseSecondTransaction { get; init; } = true;
        public bool SecondContextFirst { get; init; }
        public Action<IConsumerDescriptor> ConfigureRequestHandler { get; init; } = static _ => { };
        public string? RequestMessageId { get; init; }
        public string? TransportConnection { get; init; }
        public Func<IOrderOutcome, bool>? Check { get; init; }
        public FailFirstCommit? CommitInterceptor { get; init; }
        public SavepointCounter? SavepointCounter { get; init; }
    }

    private sealed class RunningBus(MessagingTestHost host, string connectionString, Recorder recorder)
        : IAsyncDisposable
    {
        public string ConnectionString => connectionString;

        public Recorder Recorder => recorder;

        public async Task<TResponse> RequestAsync<TResponse>(IEventRequest<TResponse> request)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            return await bus.RequestAsync(request, TestToken).AsTask().WaitAsync(s_timeout, TestToken);
        }

        public async Task PublishAsync(PersistOrder message)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(message, TestToken);
        }

        public async Task SendAsync(StoreOrder request)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IMessageBus>().SendAsync(request, TestToken);
        }

        public Task<long> CountClaimsAsync()
            => CountAsync(connectionString, "SELECT count(*) FROM inbox_messages WHERE consumer_type = @consumer",
                typeof(StoreOrderHandler).FullName);

        public async Task<int[]> ReadOrdersAsync()
        {
            await using var scope = host.Services.CreateAsyncScope();
            return await ReadOrderIdsAsync(scope.ServiceProvider.GetRequiredService<OrderContext>().Orders);
        }

        public async Task<int[]> ReadSecondaryOrdersAsync()
        {
            await using var scope = host.Services.CreateAsyncScope();
            return await ReadOrderIdsAsync(scope.ServiceProvider.GetRequiredService<SecondaryOrderContext>().Orders);
        }

        private static Task<int[]> ReadOrderIdsAsync(DbSet<Order> orders)
            => orders.OrderBy(order => order.Id).Select(order => order.Id).ToArrayAsync(TestToken);

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    private sealed class FailFirstCommit : DbTransactionInterceptor
    {
        private int _armed;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
            => Interlocked.Exchange(ref _armed, 0) == 1
                ? throw new TimeoutException("Commit failed.")
                : new ValueTask<InterceptionResult>(result);
    }

    public sealed class SavepointCounter : DbTransactionInterceptor
    {
        private int _count;

        public int CountAtHandlerStart { get; private set; } = -1;

        public void RecordHandlerStart() => CountAtHandlerStart = Volatile.Read(ref _count);

        public override ValueTask<InterceptionResult> CreatingSavepointAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return new ValueTask<InterceptionResult>(result);
        }
    }

    public sealed record Delivery(string? MessageId, bool HasReplyAddress, Exception? Exception);

    public sealed class Recorder
    {
        private int _handlerRuns;

        public int HandlerRuns => Volatile.Read(ref _handlerRuns);

        public Channel<Delivery> Deliveries { get; } = Channel.CreateUnbounded<Delivery>();

        public Channel<OrderEvent> Events { get; } = Channel.CreateUnbounded<OrderEvent>();

        public Channel<object> Replies { get; } = Channel.CreateUnbounded<object>();

        public void RecordHandlerRun() => Interlocked.Increment(ref _handlerRuns);
    }

    public enum HandlerBehavior
    {
        Accept,
        Reject,
        RejectPending,
        RejectAbortedTransaction,
        ReturnNull,
        Throw
    }

    public interface IOrderOutcome
    {
        bool Success { get; }
    }

    public sealed record OrderOutcome(bool Success, string Detail) : IOrderOutcome;

    public sealed record StoreOrder(int Id, HandlerBehavior Behavior, DateTimeOffset? ScheduledTime = null)
        : IEventRequest<OrderOutcome>;

    public sealed record OrderEvent(string Source);

    public sealed class StoreOrderHandler(
        OrderContext db,
        IMessageBus bus,
        Recorder recorder,
        IServiceProvider services) : IEventRequestHandler<StoreOrder, OrderOutcome>
    {
        public async ValueTask<OrderOutcome> HandleAsync(StoreOrder request, CancellationToken cancellationToken)
        {
            services.GetService<SavepointCounter>()?.RecordHandlerStart();
            recorder.RecordHandlerRun();
            db.Orders.Add(new Order { Id = request.Id });
            if (services.GetService<IMessageOutbox>() is not null)
            {
                await db.Outbox(bus).PublishAsync(
                    new OrderEvent("staged"),
                    new PublishOptions { ScheduledTime = request.ScheduledTime },
                    cancellationToken);
            }

            if (request.Behavior == HandlerBehavior.RejectPending)
            {
                return new OrderOutcome(false, "rejected");
            }

            await db.SaveChangesAsync(cancellationToken);
            await bus.PublishAsync(new OrderEvent("published"), cancellationToken);
            if (services.GetService<SecondaryOrderContext>() is { } second)
            {
                second.Orders.Add(new Order { Id = request.Id });
                await second.SaveChangesAsync(cancellationToken);
            }

            if (request.Behavior == HandlerBehavior.RejectAbortedTransaction)
            {
                try
                {
                    await db.Database.ExecuteSqlAsync(
                        $"INSERT INTO orders (id) VALUES ({request.Id})", cancellationToken);
                }
                catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    return new OrderOutcome(false, "unique violation");
                }
            }

            return request.Behavior switch
            {
                HandlerBehavior.Accept => new OrderOutcome(true, "accepted"),
                HandlerBehavior.ReturnNull => null!,
                HandlerBehavior.Throw => throw new InvalidOperationException("Handler threw."),
                _ => new OrderOutcome(false, "rejected")
            };
        }
    }

    public sealed class OrderEventHandler(Recorder recorder) : IEventHandler<OrderEvent>
    {
        public ValueTask HandleAsync(OrderEvent message, CancellationToken cancellationToken)
        {
            recorder.Events.Writer.TryWrite(message);
            return default;
        }
    }

    public sealed record PersistOrder(int Id);

    public sealed class PersistOrderHandler(OrderContext db, SavepointCounter counter) : IEventHandler<PersistOrder>
    {
        public async ValueTask HandleAsync(PersistOrder message, CancellationToken cancellationToken)
        {
            counter.RecordHandlerStart();
            db.Orders.Add(new Order { Id = message.Id });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public readonly record struct OrderStatus(bool Success);

    public sealed record StoreOrderWithStatus(int Id) : IEventRequest<OrderStatus>;

    public sealed class StoreOrderWithStatusHandler(OrderContext db)
        : IEventRequestHandler<StoreOrderWithStatus, OrderStatus>
    {
        public async ValueTask<OrderStatus> HandleAsync(
            StoreOrderWithStatus request,
            CancellationToken cancellationToken)
        {
            db.Orders.Add(new Order { Id = request.Id });
            await db.SaveChangesAsync(cancellationToken);
            return new OrderStatus(false);
        }
    }

    public record OrderResult(int OrderId);

    public sealed record RejectedOrder(int OrderId) : OrderResult(OrderId);

    public sealed record StoreOrderWithResult(int Id) : IEventRequest<OrderResult>;

    public sealed class StoreOrderWithResultHandler(OrderContext db)
        : IEventRequestHandler<StoreOrderWithResult, OrderResult>
    {
        public async ValueTask<OrderResult> HandleAsync(
            StoreOrderWithResult request,
            CancellationToken cancellationToken)
        {
            db.Orders.Add(new Order { Id = request.Id });
            await db.SaveChangesAsync(cancellationToken);
            return new RejectedOrder(request.Id);
        }
    }

    public sealed record MemoryOrder : IEventRequest<OrderOutcome>;

    public sealed class MemoryOrderHandler(Recorder recorder) : IEventRequestHandler<MemoryOrder, OrderOutcome>
    {
        public ValueTask<OrderOutcome> HandleAsync(MemoryOrder request, CancellationToken cancellationToken)
        {
            recorder.RecordHandlerRun();
            return new(new OrderOutcome(false, "rejected"));
        }
    }

    public sealed class Order
    {
        public int Id { get; set; }
    }

    public sealed class OrderContext(DbContextOptions<OrderContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresInbox();
            modelBuilder.AddPostgresOutbox();
            ConfigureOrderTable(modelBuilder);
        }
    }

    public sealed class SecondaryOrderContext(DbContextOptions<SecondaryOrderContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => ConfigureOrderTable(modelBuilder);
    }

    private static void ConfigureOrderTable(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(entity =>
        {
            entity.ToTable("orders");
            entity.Property(order => order.Id).HasColumnName("id").ValueGeneratedNever();
        });
    }

    public sealed class MemoryOrderContext(DbContextOptions<MemoryOrderContext> options) : DbContext(options);
}
