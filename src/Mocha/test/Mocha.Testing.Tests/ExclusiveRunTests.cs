using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Testing.Tests;

public sealed class ExclusiveRunTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };
    private static readonly TestRunOptions s_causal = s_options with
    {
        Attribution = RunAttribution.Causal
    };

    [Fact]
    public async Task RunAsync_Should_IncludeHandlerOutput_When_OutputStartsNewConversationWithoutCause()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Packer>()
                .AddTestEventHandler<Shipped>(_ => { }, "carrier")
                .UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            if (context.Message is Shipped)
                            {
                                context.ConversationId = "unrelated";
                                context.CausationId = null;
                            }

                            return next(context);
                        },
                        "Detach"),
                    before: "Instrumentation"),
            ct);

        // act
        var run = await host.RunAsync(bus => bus.PublishAsync(new Ordered(1), ct), s_options, ct);

        // assert
        var shipped = Assert.Single(run.Published<Shipped>());
        Assert.Equal(new Shipped(1), shipped.Message);
        Assert.Equal("unrelated", shipped.ConversationId);
        Assert.Null(shipped.CausationId);
        Assert.Equal(["carrier"], run.Consumed<Shipped>().Select(m => m.ConsumerName));
    }

    [Fact]
    public async Task RunAsync_Should_IncludeMessages_When_DispatchDoesNotFlowExecutionContext()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await SessionHost.StartAsync(
            b => b.AddTestEventHandler<Ordered>(_ => { }, "warehouse"),
            ct);

        // act
        var run = await host.Tracker.RunAsync(
            async () =>
            {
                Task publish;
                using (ExecutionContext.SuppressFlow())
                {
                    publish = Task.Run(
                        () => host.Bus.PublishAsync(new Ordered(2), ct).AsTask(),
                        ct);
                }

                await publish;
            },
            s_options,
            ct);

        // assert
        Assert.Equal([new Ordered(2)], run.Published<Ordered>().Select(m => m.Message));
        Assert.Equal(["warehouse"], run.Consumed<Ordered>().Select(m => m.ConsumerName));
        Assert.Throws<MessageTrackingException>(run.ShouldNotHavePublished<Ordered>);
    }

    [Fact]
    public async Task RunAsync_Should_RefuseCausalRun_When_ExclusiveRunIsOpen()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Ordered>(_ => { }),
            ct);
        var exclusive = host.RunAsync(
            async bus =>
            {
                await bus.PublishAsync(new Ordered(3), ct);
                opened.SetResult();
                await release.Task;
            },
            s_options,
            ct);
        await opened.Task.WaitAsync(ct);

        // act
        Exception? refusal;
        try
        {
            refusal = await Record.ExceptionAsync(
                () => host.RunAsync(bus => bus.PublishAsync(new Ordered(4), ct), s_causal, ct));
        }
        finally
        {
            release.TrySetResult();
        }

        var run = await exclusive;

        // assert
        Assert.Equal(
            "An exclusive run is open on this tracker, so a causal run cannot start. Await the "
                + "exclusive run first, or set TestRunOptions.Attribution to "
                + "RunAttribution.Causal on every run that overlaps.",
            Assert.IsType<MessageTrackingException>(refusal).Headline());
        Assert.Equal([new Ordered(3)], run.Published<Ordered>().Select(m => m.Message));
    }

    [Fact]
    public async Task RunAsync_Should_RefuseExclusiveRun_When_CausalRunIsOpen()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Ordered>(_ => { }),
            ct);
        var causal = host.RunAsync(
            async bus =>
            {
                await bus.PublishAsync(new Ordered(5), ct);
                opened.SetResult();
                await release.Task;
            },
            s_causal,
            ct);
        await opened.Task.WaitAsync(ct);

        // act
        Exception? refusal;
        try
        {
            refusal = await Record.ExceptionAsync(
                () => host.RunAsync(bus => bus.PublishAsync(new Ordered(6), ct), s_options, ct));
        }
        finally
        {
            release.TrySetResult();
        }

        var run = await causal;

        // assert
        Assert.Equal(
            "Another run is open on this tracker. An exclusive run holds everything the tracker "
                + "records while it is open, so it cannot overlap another run. Await the open run "
                + "first, or set TestRunOptions.Attribution to RunAttribution.Causal on every run "
                + "that overlaps.",
            Assert.IsType<MessageTrackingException>(refusal).Headline());
        Assert.Equal([new Ordered(5)], run.Published<Ordered>().Select(m => m.Message));
    }

    [Fact]
    public async Task ContinueAsync_Should_OpenNewWindowWithTheRunsOptions_When_RunIsExclusive()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard())
                .AddTestEventHandler<Ordered>(
                    o =>
                    {
                        if (o.Id == 8)
                        {
                            throw new InvalidOperationException("out of stock");
                        }
                    },
                    "warehouse"),
            ct);
        var first = await host.RunAsync(
            b => b.PublishAsync(new Ordered(7), ct),
            s_options with { AllowFailures = true },
            ct);

        // act
        var second = await first.ContinueAsync(
            async () =>
            {
                Task publish;
                using (ExecutionContext.SuppressFlow())
                {
                    publish = Task.Run(() => PublishAsync(host.Services, new Ordered(8), ct), ct);
                }

                await publish;
            },
            ct);

        // assert
        Assert.Equal([new Ordered(7)], first.Published<Ordered>().Select(m => m.Message));
        Assert.Equal([new Ordered(8)], second.Published<Ordered>().Select(m => m.Message));
        Assert.Equal(["out of stock"], second.Failed.Select(m => m.Error?.Message));
        Assert.Empty(second.Consumed);
    }

    [Fact]
    public async Task RunAsync_Should_RejectInclude_When_RunIsExclusive()
    {
        // arrange
        var tracker = new MessageTracker();
        var options = s_options with { Include = _ => true };

        // act
        var error = await Record.ExceptionAsync(
            () => tracker.RunAsync(() => default, options, TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(
            "TestRunOptions.Include selects the roots of a causal run. An exclusive run holds "
                + "everything the tracker records, so remove Include or set "
                + "TestRunOptions.Attribution to RunAttribution.Causal. (Parameter 'options')",
            Assert.IsType<ArgumentException>(error).Message);
    }

    [Theory]
    [InlineData(RunAttribution.Exclusive, RunAttribution.Causal)]
    [InlineData(RunAttribution.Causal, RunAttribution.Exclusive)]
    public async Task ContinueAsync_Should_RejectOptions_When_TheyChangeTheAttribution(
        RunAttribution attribution,
        RunAttribution changed)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var run = await tracker.RunAsync(
            () => default,
            s_options with { Attribution = attribution },
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => run.ContinueAsync(() => default, s_options with { Attribution = changed }, ct));

        // assert
        Assert.Equal(
            $"The run is {attribution} and a continuation keeps its attribution. Set "
                + $"TestRunOptions.Attribution to RunAttribution.{attribution} or continue "
                + "without options. (Parameter 'options')",
            Assert.IsType<ArgumentException>(error).Message);
    }

    private static async Task PublishAsync(
        IServiceProvider services,
        Ordered message,
        CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .PublishAsync(message, cancellationToken);
    }

    public sealed record Ordered(int Id);

    public sealed record Shipped(int Id);

    public sealed class Packer(IMessageBus bus) : IEventHandler<Ordered>
    {
        public ValueTask HandleAsync(Ordered message, CancellationToken cancellationToken)
            => bus.PublishAsync(new Shipped(message.Id), cancellationToken);
    }
}
