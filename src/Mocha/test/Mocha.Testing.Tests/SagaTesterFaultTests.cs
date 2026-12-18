using Mocha.Sagas;
using Mocha.TestHelpers;
using Xunit.Sdk;

namespace Mocha.Testing.Tests;

public sealed class SagaTesterFaultTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Fact]
    [Trait("KnownDefect", "H11")]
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
        await KnownDefect.ExpectAsync<XunitException>(
            "H11",
            () =>
            {
                Assert.Equal(fromRuntime, fromTester);
                return Task.CompletedTask;
            });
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
