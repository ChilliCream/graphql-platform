using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory.Tests.Helpers;

namespace Mocha.Transport.InMemory.Tests.Behaviors;

public sealed class BatchLineageTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Publish_Should_ContinueTheConversation_When_AllBatchMembersShareIt()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.Services.AddSingleton(probe);
            b.AddConsumer<Splitter>();
            b.AddBatchHandler<Summarizer>(options => options.MaxBatchSize = 2);
            b.AddConsumer<SummarySpy>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Order(1), ct);
        var summary = await probe.Summary.Task.WaitAsync(s_timeout, ct);

        // assert
        var conversation = Assert.Single(summary.Members.Distinct());
        Assert.NotNull(conversation);
        Assert.Equal(conversation, summary.ConversationId);
        Assert.NotNull(summary.CausationId);
    }

    [Fact]
    public async Task Publish_Should_StartNewConversation_When_BatchMembersComeFromDifferentConversations()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.Services.AddSingleton(probe);
            b.AddBatchHandler<Summarizer>(options => options.MaxBatchSize = 2);
            b.AddConsumer<SummarySpy>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Line(1), ct);
        await bus.PublishAsync(new Line(2), ct);
        var summary = await probe.Summary.Task.WaitAsync(s_timeout, ct);

        // assert
        Assert.Equal(2, summary.Members.Distinct().Count());
        Assert.NotNull(summary.ConversationId);
        Assert.All(summary.Members, id => Assert.NotEqual(summary.ConversationId, id));
        Assert.NotNull(summary.CausationId);
    }

    public sealed record Order(int Id);

    public sealed record Line(int Id);

    public sealed record Summary(int Count);

    public sealed record Observed(string?[] Members, string? ConversationId, string? CausationId);

    public sealed class Probe
    {
        public string?[] Members { get; set; } = [];

        public TaskCompletionSource<Observed> Summary { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class Splitter : IConsumer<Order>
    {
        public async ValueTask ConsumeAsync(IConsumeContext<Order> context)
        {
            var bus = context.Services.GetRequiredService<IMessageBus>();
            await bus.PublishAsync(new Line(1), context.CancellationToken);
            await bus.PublishAsync(new Line(2), context.CancellationToken);
        }
    }

    public sealed class Summarizer(IMessageBus bus, Probe probe) : IBatchEventHandler<Line>
    {
        public async ValueTask HandleAsync(IMessageBatch<Line> batch, CancellationToken cancellationToken)
        {
            probe.Members = [.. Enumerable.Range(0, batch.Count).Select(i => batch.GetContext(i).ConversationId)];
            await bus.PublishAsync(new Summary(batch.Count), cancellationToken);
        }
    }

    public sealed class SummarySpy(Probe probe) : IConsumer<Summary>
    {
        public ValueTask ConsumeAsync(IConsumeContext<Summary> context)
        {
            probe.Summary.TrySetResult(new Observed(probe.Members, context.ConversationId, context.CausationId));
            return default;
        }
    }
}
