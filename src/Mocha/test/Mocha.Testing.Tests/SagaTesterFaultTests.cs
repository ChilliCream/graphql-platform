using Mocha.Events;
using Mocha.Sagas;

namespace Mocha.Testing.Tests;

public sealed class SagaTesterFaultTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Fact]
    public async Task FaultAsync_Should_DeliverTheRuntimesFault_When_HandlerThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var host = await InMemoryTestHost.StartAsync(
            b => b.AddSaga<LoanSaga>()
                .AddRequestHandler<Find, Book>(
                    _ => throw new InvalidOperationException("internal detail")),
            ct);
        await using var cleanup = host.DisposeIgnoringUnobservedWork();
        await using var session = host.Tracker.BeginSession(s_deadline);
        Rejection? fromRuntime = null;
        await host.RunAsync(
            async bus => fromRuntime = await bus.RequestAsync(new Borrow(25), ct),
            s_options with { AllowFailures = true },
            ct);
        await session.WaitForSettledAsync<Rejection>(ct);
        await using var saga = SagaTester.Create(new LoanSaga());
        var started = await saga.ExecuteAsync(new Borrow(25), ct);
        var find = Assert.Single(started.Sends<Find>());

        // act
        var step = await saga.FaultAsync(
            find,
            new InvalidOperationException("internal detail"),
            ct);

        // assert
        var fromTester = Assert.Single(step.Replies<Rejection>()).Message;
        Assert.NotNull(fromRuntime);
        Assert.NotNull(fromRuntime.Code);
        Assert.NotNull(fromTester.Code);
        Assert.Equal(fromRuntime, fromTester);
    }

    [Fact]
    public async Task FaultAsync_Should_DeliverTheGenericCodeAndTheTypeName_When_ExceptionHasDetail()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var saga = SagaTester.Create(new LoanSaga());
        var started = await saga.ExecuteAsync(new Borrow(25), ct);
        var find = Assert.Single(started.Sends<Find>());

        // act
        var step = await saga.FaultAsync(
            find,
            new InvalidOperationException("internal detail"),
            ct);

        // assert
        Assert.Equal(
            new Rejection(
                "Exception",
                "The message faulted with an exception of type System.InvalidOperationException"),
            Assert.Single(step.Replies<Rejection>()).Message);
    }

    [Fact]
    public async Task FaultAsync_Should_KeepTheIdentifiersOfTheSend_When_SagaReadsTheFault()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        NotAcknowledgedEvent? delivered = null;
        var saga = Saga.Create<LoanState>(s =>
        {
            s.Initially()
                .OnRequest<Borrow>()
                .StateFactory(m => new LoanState { BookId = m.BookId })
                .Send(state => new Find(state.BookId))
                .TransitionTo("Waiting");
            s.During("Waiting")
                .OnFault()
                .Then((_, fault) => delivered = fault)
                .TransitionTo("Failed");
            s.Finally("Failed");
        });
        await using var tester = SagaTester.Create(saga);
        var started = await tester.ExecuteAsync(new Borrow(25), ct);
        var find = Assert.Single(started.Sends<Find>());

        // act
        await tester.FaultAsync(find, new TimeoutException("internal detail"), ct);

        // assert
        Assert.Equal(
            new NotAcknowledgedEvent(
                find.Record.CorrelationId,
                find.Record.MessageId,
                "Exception",
                "The message faulted with an exception of type System.TimeoutException"),
            delivered);
    }

    public sealed record Book(int Id);

    public sealed record Find(int Id) : IEventRequest<Book>;

    public sealed record Borrow(int BookId) : IEventRequest<Rejection>;

    public sealed record Rejection(string? Code, string? Message);

    public sealed class LoanState : SagaStateBase
    {
        public int BookId { get; init; }

        public string? Code { get; set; }

        public string? Message { get; set; }
    }

    public sealed class LoanSaga : Saga<LoanState>
    {
        protected override void Configure(ISagaDescriptor<LoanState> descriptor)
        {
            descriptor.Initially()
                .OnRequest<Borrow>()
                .StateFactory(m => new LoanState { BookId = m.BookId })
                .Send(s => new Find(s.BookId))
                .TransitionTo("Waiting");
            descriptor.During("Waiting")
                .OnFault()
                .Then((s, fault) =>
                {
                    s.Code = fault.ErrorCode;
                    s.Message = fault.ErrorMessage;
                })
                .TransitionTo("Failed");
            descriptor.Finally("Failed").Respond(s => new Rejection(s.Code, s.Message));
        }
    }
}
