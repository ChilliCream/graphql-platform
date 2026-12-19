using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory.Tests.Helpers;

namespace Mocha.Transport.InMemory.Tests.Behaviors;

public sealed class ScopedLineageTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Publish_Should_CarryConversationAndCause_When_HandlerPublishesDirectly()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.Services.AddSingleton(probe);
            b.AddConsumer<Publisher>();
            b.AddConsumer<FollowSpy>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Trigger("a", Route.Direct), ct);
        var follow = await probe.Follow("a").WaitAsync(s_timeout, ct);

        // assert
        var trigger = probe.Triggers["a"];
        Assert.Equal(trigger.ConversationId, follow.ConversationId);
        Assert.Equal(trigger.MessageId, follow.CausationId);
    }

    [Fact]
    public async Task Publish_Should_CarryConversationAndCause_When_HandlerPublishesThroughItsOwnScope()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.Services.AddSingleton(probe);
            b.AddConsumer<Publisher>();
            b.AddConsumer<FollowSpy>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Trigger("a", Route.OwnScope), ct);
        var follow = await probe.Follow("a").WaitAsync(s_timeout, ct);

        // assert
        var trigger = probe.Triggers["a"];
        Assert.Equal(trigger.ConversationId, follow.ConversationId);
        Assert.Equal(trigger.MessageId, follow.CausationId);
    }

    [Fact]
    public async Task Publish_Should_CarryItsOwnCause_When_TwoConsumersPublishThroughScopesConcurrently()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.Services.AddSingleton(probe);
            b.AddConsumer<Publisher>();
            b.AddConsumer<OtherPublisher>();
            b.AddConsumer<FollowSpy>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Trigger("a", Route.OwnScopeWhenBothRun), ct);
        await bus.PublishAsync(new OtherTrigger("b"), ct);
        var first = await probe.Follow("a").WaitAsync(s_timeout, ct);
        var second = await probe.Follow("b").WaitAsync(s_timeout, ct);

        // assert
        Assert.Equal(probe.Triggers["a"].MessageId, first.CausationId);
        Assert.Equal(probe.Triggers["a"].ConversationId, first.ConversationId);
        Assert.Equal(probe.Triggers["b"].MessageId, second.CausationId);
        Assert.Equal(probe.Triggers["b"].ConversationId, second.ConversationId);
    }

    [Fact]
    public async Task Publish_Should_StartNewConversation_When_WorkOutlivesTheConsumer()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.Services.AddSingleton(probe);
            b.Services.AddScoped<ScopeEnd>();
            b.AddConsumer<Publisher>();
            b.AddConsumer<FollowSpy>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Trigger("a", Route.OwnScopeAfterConsumerEnded), ct);
        var follow = await probe.Follow("a").WaitAsync(s_timeout, ct);

        // assert
        Assert.Null(follow.CausationId);
        Assert.NotEqual(probe.Triggers["a"].ConversationId, follow.ConversationId);
    }

    [Fact]
    public async Task Publish_Should_CarryTheBatchAsCause_When_BatchHandlerPublishesThroughItsOwnScope()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.Services.AddSingleton(probe);
            b.AddBatchHandler<BatchPublisher>(options => options.MaxBatchSize = 1);
            b.AddConsumer<FollowSpy>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Item("a"), ct);
        var direct = await probe.Follow("a:direct").WaitAsync(s_timeout, ct);
        var scoped = await probe.Follow("a:scoped").WaitAsync(s_timeout, ct);

        // assert
        Assert.NotNull(direct.CausationId);
        Assert.Equal(direct.CausationId, scoped.CausationId);
    }

    public enum Route
    {
        Direct,
        OwnScope,
        OwnScopeWhenBothRun,
        OwnScopeAfterConsumerEnded
    }

    public sealed record Trigger(string Label, Route Route);

    public sealed record OtherTrigger(string Label);

    public sealed record Item(string Label);

    public sealed record Follow(string Label);

    public sealed record Lineage(string? MessageId, string? ConversationId, string? CausationId);

    public sealed class Probe
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource<Lineage>> _follows = new();
        private readonly TaskCompletionSource _firstRuns = Create();
        private readonly TaskCompletionSource _secondRuns = Create();

        public ConcurrentDictionary<string, Lineage> Triggers { get; } = new();

        public Task BothRun => Task.WhenAll(_firstRuns.Task, _secondRuns.Task);

        public Task<Lineage> Follow(string label) => Source(label).Task;

        public void FirstRuns() => _firstRuns.TrySetResult();

        public void SecondRuns() => _secondRuns.TrySetResult();

        public void Record(string label, Lineage lineage) => Source(label).TrySetResult(lineage);

        private TaskCompletionSource<Lineage> Source(string label)
            => _follows.GetOrAdd(
                label,
                static _ => new TaskCompletionSource<Lineage>(TaskCreationOptions.RunContinuationsAsynchronously));

        private static TaskCompletionSource Create() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class ScopeEnd : IAsyncDisposable
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Ended => _ended.Task;

        public ValueTask DisposeAsync()
        {
            _ended.TrySetResult();
            return default;
        }
    }

    public sealed class Publisher(Probe probe, IServiceScopeFactory scopes) : IConsumer<Trigger>
    {
        public async ValueTask ConsumeAsync(IConsumeContext<Trigger> context)
        {
            var message = context.Message;
            var follow = new Follow(message.Label);
            probe.Triggers[message.Label] = new Lineage(context.MessageId, context.ConversationId, context.CausationId);

            switch (message.Route)
            {
                case Route.Direct:
                    await context.Services.GetRequiredService<IMessageBus>()
                        .PublishAsync(follow, context.CancellationToken);
                    break;

                case Route.OwnScope:
                    await PublishThroughOwnScopeAsync(scopes, follow, context.CancellationToken);
                    break;

                case Route.OwnScopeWhenBothRun:
                    probe.FirstRuns();
                    await probe.BothRun;
                    await PublishThroughOwnScopeAsync(scopes, follow, context.CancellationToken);
                    break;

                case Route.OwnScopeAfterConsumerEnded:
                    var ended = context.Services.GetRequiredService<ScopeEnd>().Ended;
                    _ = Task.Run(
                        async () =>
                        {
                            await ended;
                            await PublishThroughOwnScopeAsync(scopes, follow, CancellationToken.None);
                        },
                        CancellationToken.None);
                    break;
            }
        }
    }

    public sealed class OtherPublisher(Probe probe, IServiceScopeFactory scopes) : IConsumer<OtherTrigger>
    {
        public async ValueTask ConsumeAsync(IConsumeContext<OtherTrigger> context)
        {
            var label = context.Message.Label;
            probe.Triggers[label] = new Lineage(context.MessageId, context.ConversationId, context.CausationId);
            probe.SecondRuns();
            await probe.BothRun;
            await PublishThroughOwnScopeAsync(scopes, new Follow(label), context.CancellationToken);
        }
    }

    public sealed class BatchPublisher(IMessageBus bus, IServiceScopeFactory scopes) : IBatchEventHandler<Item>
    {
        public async ValueTask HandleAsync(IMessageBatch<Item> batch, CancellationToken cancellationToken)
        {
            var label = batch[0].Label;
            await bus.PublishAsync(new Follow($"{label}:direct"), cancellationToken);
            await PublishThroughOwnScopeAsync(scopes, new Follow($"{label}:scoped"), cancellationToken);
        }
    }

    public sealed class FollowSpy(Probe probe) : IConsumer<Follow>
    {
        public ValueTask ConsumeAsync(IConsumeContext<Follow> context)
        {
            probe.Record(
                context.Message.Label,
                new Lineage(context.MessageId, context.ConversationId, context.CausationId));
            return default;
        }
    }

    private static async Task PublishThroughOwnScopeAsync(
        IServiceScopeFactory scopes,
        Follow follow,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(follow, cancellationToken);
    }
}
