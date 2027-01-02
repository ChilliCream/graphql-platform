using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Sagas;
using Mocha.Testing;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

/// <summary>
/// The harness on a saga whose store joins the transaction of the consumer.
/// </summary>
public sealed class HarnessSagaTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly Guid s_loanId = new("0199c000-0000-7000-8000-000000000001");

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Transitioned_Should_ListOnlyTheStepThatStayed_When_TheStoreJoins(
        int failures)
    {
        // arrange
        var reported = new ReportedSteps();
        var remaining = failures;
        await using var provider = await StartAsync(
            bus =>
            {
                bus.AddDiagnosticEventListener(reported);
                bus.AddResilience(
                    policy => policy
                        .On<InvalidOperationException>()
                        .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));
                // Runs inside the transaction, so its failure rolls the step back.
                bus.ConfigureMessageBus(
                    h => h.UseConsume(
                        new ConsumerMiddlewareConfiguration(
                            (_, next) => async context =>
                            {
                                await next(context);

                                if (Interlocked.Decrement(ref remaining) >= 0)
                                {
                                    throw new InvalidOperationException("The attempt failed.");
                                }
                            },
                            "FailAfterTheStep")));
            },
            useOutbox: false);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        harness.On<CheckCredit>().NeverReply();

        // act
        await PublishAsync(provider, new LoanRequested(s_loanId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(Enumerable.Repeat(false, failures + 1), reported.IsCommitted);
        Assert.Equal(
            [(StateNames.Initial, "Checking")],
            harness.Transitioned<LoanState>().Select(t => (t.From, t.To)));
    }

    [Fact]
    public async Task Requested_Should_HoldTheRequestOfASaga_When_ItLeavesThroughTheOutbox()
    {
        // arrange
        await using var provider = await StartAsync(static _ => { }, useOutbox: true);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        harness.On<CheckCredit>().Reply(new CreditChecked());

        // act
        await PublishAsync(provider, new LoanRequested(s_loanId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Single(harness.Requested<CheckCredit>());
        Assert.Empty(harness.Sent<CheckCredit>());
        Assert.Equal(
            ["Checking", "Granted"],
            harness.Transitioned<LoanState>().Select(t => t.To));
        harness.Verify();
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Fail_When_NothingAnswersARequestFromTheOutbox()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.Host(info => info.ServiceName("loans")),
            useOutbox: true);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await PublishAsync(provider, new LoanRequested(s_loanId));

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => harness.WaitUntilIdleAsync(TestToken));

        // assert
        Assert.Equal(
            "HarnessSagaTests.CheckCredit was sent by loan-saga, but nothing answers it:\n"
            + "no handler in 'loans', and no harness.On<HarnessSagaTests.CheckCredit>() "
            + "in this test.",
            error.Message);
    }

    private async Task<ServiceProvider> StartAsync(
        Action<IMessageBusHostBuilder> configure,
        bool useOutbox)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var bus = services.AddMessageBusTestHarness().AddMessageBus().AddSaga<LoanSaga>();
        bus.AddEntityFramework<TestDbContext>(
            ef =>
            {
                if (useOutbox)
                {
                    ef.UsePostgresOutbox();
                }

                ef.UseTransaction();
                ef.AddPostgresSagas();
            });
        configure(bus);
        bus.AddPostgres(t => t.ConnectionString(connectionString));

        var provider = services.BuildServiceProvider(validateScopes: true);
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await db.Database.EnsureCreatedAsync(TestToken);
        }

        await provider.GetRequiredService<MessageBusTestHarness>().StartAsync(TestToken);
        return provider;
    }

    private static async Task PublishAsync(ServiceProvider provider, LoanRequested message)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(message, TestToken);
        await transaction.CommitAsync(TestToken);
    }

    public sealed record LoanRequested(Guid LoanId);

    public sealed record CheckCredit(Guid LoanId) : IEventRequest<CreditChecked>;

    public sealed record CreditChecked;

    public sealed class LoanState : SagaStateBase;

    public sealed class LoanSaga : Saga<LoanState>
    {
        protected override void Configure(ISagaDescriptor<LoanState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<LoanRequested>()
                .StateFactory(e => new LoanState { Id = e.LoanId })
                .Send(state => new CheckCredit(state.Id))
                .TransitionTo("Checking");

            descriptor.During("Checking").OnReply<CreditChecked>().TransitionTo("Granted");

            descriptor.Finally("Granted");
        }
    }

    private sealed class ReportedSteps : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public ConcurrentQueue<bool> IsCommitted { get; } = new();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.SagaStep is { } step)
            {
                IsCommitted.Enqueue(step.IsCommitted);
            }
        }
    }
}
