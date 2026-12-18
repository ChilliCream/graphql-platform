using Mocha.TestHelpers;
using Xunit.Sdk;

namespace Mocha.Testing.Tests;

public sealed class ConsumerOutcomeTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Fact]
    [Trait("KnownDefect", "B9")]
    public async Task WaitForConsumedAsync_Should_Fail_When_OuterMiddlewareFailedAfterTheHandler()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartWithFailingAuditAsync(ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Book(42), ct),
            s_options with { AllowFailures = true },
            ct);

        // act
        var wait = await Record.ExceptionAsync(
            () => session.WaitForConsumedAsync<Book, Librarian>(cancellationToken: ct));

        // assert
        Assert.Empty(run.Consumed);
        Assert.Equal(["audit failed"], run.Failed.Select(m => m.Error?.Message));
        Assert.Empty(session.Snapshot().Consumed);
        await KnownDefect.ExpectAsync<XunitException>(
            "B9",
            () =>
            {
                Assert.NotNull(wait);
                return Task.CompletedTask;
            });
    }

    [Fact]
    [Trait("KnownDefect", "B9")]
    public async Task Consumed_Should_KeepEarlierSuccess_When_LaterMessageWithTheSameIdFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Strict>()
                .UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            context.MessageId = "fixed-wire-id";
                            return next(context);
                        },
                        "Ids"),
                    before: "Instrumentation"),
            ct);
        var succeeded = await host.RunAsync(
            bus => bus.PublishAsync(new Book(1), ct),
            s_options,
            ct);
        var failed = await host.RunAsync(
            bus => bus.PublishAsync(new Book(2), ct),
            s_options with { AllowFailures = true },
            ct);

        // act
        var all = host.Tracker.Snapshot();

        // assert
        Assert.Equal([new Book(1)], succeeded.Consumed.Select(m => m.Message));
        Assert.Empty(failed.Consumed);
        Assert.Equal(["book 2 rejected"], failed.Failed.Select(m => m.Error?.Message));
        await KnownDefect.ExpectAsync<XunitException>(
            "B9",
            () =>
            {
                Assert.Equal([new Book(1)], all.Consumed.Select(m => m.Message));
                return Task.CompletedTask;
            });
    }

    private static Task<InMemoryTestHost> StartWithFailingAuditAsync(CancellationToken ct)
        => InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard())
                .AddEventHandler<Librarian>()
                .UseConsume(
                    new ConsumerMiddlewareConfiguration(
                        (_, next) => async context =>
                        {
                            await next(context);
                            throw new InvalidOperationException("audit failed");
                        },
                        "Audit"),
                    before: "Instrumentation"),
            ct);

    public sealed record Book(int Id);

    public sealed class Librarian : IEventHandler<Book>
    {
        public ValueTask HandleAsync(Book message, CancellationToken cancellationToken) => default;
    }

    public sealed class Strict : IEventHandler<Book>
    {
        public ValueTask HandleAsync(Book message, CancellationToken cancellationToken)
            => message.Id == 2 ? throw new InvalidOperationException("book 2 rejected") : default;
    }
}
