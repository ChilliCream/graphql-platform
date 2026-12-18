using Mocha.Sagas;
using Mocha.TestHelpers;
using Xunit.Sdk;

namespace Mocha.Testing.Tests;

public sealed class RunMembershipTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Fact]
    [Trait("KnownDefect", "B7")]
    public async Task RunAsync_Should_IncludeMessage_When_DispatchCarriesAnImportedCause()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Book>(_ => { }, "reader")
                .UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            context.CausationId = "upstream";
                            return next(context);
                        },
                        "Bridge"),
                    before: "Instrumentation"),
            ct);
        await using var cleanup = host.DisposeIgnoringUnobservedWork();
        await using var session = host.Tracker.BeginSession(s_deadline);

        // act
        var run = await host.RunAsync(bus => bus.PublishAsync(new Book(1), ct), s_options, ct);
        await session.WaitForSettledAsync<Book>(ct);

        // assert
        Assert.Equal(
            [new Book(1)],
            host.Tracker.Snapshot().Published<Book>().Select(m => m.Message));
        await KnownDefect.ExpectAsync<XunitException>(
            "B7",
            () =>
            {
                Assert.Equal([new Book(1)], run.Published<Book>().Select(m => m.Message));
                return Task.CompletedTask;
            });
    }

    [Fact]
    [Trait("KnownDefect", "B7")]
    public async Task RunAsync_Should_IncludeFinalReply_When_SagaAnswersTheRequest()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var host = await InMemoryTestHost.StartAsync(
            b => b.AddSaga<LoanSaga>()
                .AddRequestHandler<Find, Book>(f => new Book(f.Id)),
            ct);
        await using var cleanup = host.DisposeIgnoringUnobservedWork();
        await using var session = host.Tracker.BeginSession(s_deadline);
        Receipt? receipt = null;

        // act
        var run = await host.RunAsync(
            async bus => receipt = await bus.RequestAsync(new Borrow(25), ct),
            s_options,
            ct);
        await session.WaitForSettledAsync<Receipt>(ct);

        // assert
        Assert.Equal(new Receipt(25), receipt);
        Assert.Equal(
            [new Receipt(25)],
            host.Tracker.Snapshot().Dispatched.Select(m => m.Message).OfType<Receipt>());
        await KnownDefect.ExpectAsync<XunitException>(
            "B7",
            () =>
            {
                Assert.Equal(
                    [new Receipt(25)],
                    run.Dispatched.Select(m => m.Message).OfType<Receipt>());
                return Task.CompletedTask;
            });
    }

    [Fact]
    [Trait("KnownDefect", "B7")]
    public async Task RunAsync_Should_IncludeBatchOutput_When_BatchHandlerPublishes()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var host = await InMemoryTestHost.StartAsync(
            b => b.AddBatchHandler<Shelver>(o =>
                {
                    o.MaxBatchSize = 2;
                    o.BatchTimeout = TimeSpan.FromDays(1);
                })
                .AddEventHandler<Book>(_ => { }, "reader"),
            ct);
        await using var cleanup = host.DisposeIgnoringUnobservedWork();
        await using var session = host.Tracker.BeginSession(s_deadline);

        // act
        var run = await host.RunAsync(
            async bus =>
            {
                await bus.PublishAsync(new Loan(1), ct);
                await bus.PublishAsync(new Loan(2), ct);
            },
            s_options,
            ct);
        await session.WaitForSettledAsync<Book>(ct);

        // assert
        Assert.Equal(2, run.Consumed<Loan>().Count);
        Assert.Equal(
            [new Book(2)],
            host.Tracker.Snapshot().Published<Book>().Select(m => m.Message));
        await KnownDefect.ExpectAsync<XunitException>(
            "B7",
            () =>
            {
                Assert.Equal([new Book(2)], run.Published<Book>().Select(m => m.Message));
                return Task.CompletedTask;
            });
    }

    [Fact]
    [Trait("KnownDefect", "B8")]
    public async Task RunAsync_Should_RefuseSecondRun_When_AnotherRunIsStillOpen()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Book>(_ => { }, "reader")
                .UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            context.ConversationId = "import-17";
                            return next(context);
                        },
                        "Import"),
                    before: "Instrumentation"),
            ct);
        var first = host.RunAsync(
            async bus =>
            {
                await bus.PublishAsync(new Book(1), ct);
                opened.SetResult();
                await release.Task;
            },
            s_options,
            ct);
        await opened.Task.WaitAsync(ct);

        // act
        Exception? refusal;
        bool firstWasOpen;
        try
        {
            refusal = await Record.ExceptionAsync(
                () => host.RunAsync(bus => bus.PublishAsync(new Book(2), ct), s_options, ct));
            firstWasOpen = !first.IsCompleted;
        }
        finally
        {
            release.TrySetResult();
        }

        await first;

        // assert
        Assert.True(firstWasOpen);
        await KnownDefect.ExpectAsync<XunitException>(
            "B8",
            () =>
            {
                Assert.NotNull(refusal);
                return Task.CompletedTask;
            });
    }

    public sealed record Book(int Id);

    public sealed record Loan(int Id);

    public sealed record Find(int Id) : IEventRequest<Book>;

    public sealed record Borrow(int BookId) : IEventRequest<Receipt>;

    public sealed record Receipt(int BookId);

    public sealed class Shelver(IMessageBus bus) : IBatchEventHandler<Loan>
    {
        public async ValueTask HandleAsync(
            IMessageBatch<Loan> batch,
            CancellationToken cancellationToken)
        {
            await bus.PublishAsync(new Book(batch.Count), cancellationToken);
        }
    }

    public sealed class LoanState : SagaStateBase
    {
        public int BookId { get; init; }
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
            descriptor.During("Waiting").OnReply<Book>().TransitionTo("Done");
            descriptor.Finally("Done").Respond(s => new Receipt(s.BookId));
        }
    }
}
