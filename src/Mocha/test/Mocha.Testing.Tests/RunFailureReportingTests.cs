using Mocha.TestHelpers;
using Xunit.Sdk;

namespace Mocha.Testing.Tests;

public sealed class RunFailureReportingTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Fact]
    [Trait("KnownDefect", "H4")]
    public async Task RunAsync_Should_FailWithTimeline_When_RequestInTheActionFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddRequestHandler<Find, Book>(
                _ => throw new InvalidOperationException("catalog offline")),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                async bus => await bus.RequestAsync(new Find(1), ct),
                s_options,
                ct));

        // assert
        Assert.NotNull(error);
        Assert.NotEmpty(host.Tracker.Snapshot().Failed<Find>());
        await KnownDefect.ExpectAsync<XunitException>(
            "H4",
            () =>
            {
                var tracking = Assert.IsType<MessageTrackingException>(error);
                Assert.Contains(nameof(Find), tracking.DiagnosticOutput);
                return Task.CompletedTask;
            });
    }

    [Fact]
    [Trait("KnownDefect", "H5")]
    public async Task RunAsync_Should_Fail_When_SentCommandHasNoHandler()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Book>(_ => { }),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(bus => bus.SendAsync(new Shelve(1), ct), s_options, ct));

        // assert
        Assert.Equal(
            [new Shelve(1)],
            host.Tracker.Snapshot().Sent<Shelve>().Select(m => m.Message));
        await KnownDefect.ExpectAsync<XunitException>(
            "H5",
            () =>
            {
                Assert.NotNull(error);
                return Task.CompletedTask;
            });
    }

    public sealed record Book(int Id);

    public sealed record Find(int Id) : IEventRequest<Book>;

    public sealed record Shelve(int Id);
}
