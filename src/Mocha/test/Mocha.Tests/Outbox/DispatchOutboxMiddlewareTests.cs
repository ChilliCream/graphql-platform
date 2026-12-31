using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Outbox;

namespace Mocha.Tests.Outbox;

public sealed class DispatchOutboxMiddlewareTests
{
    [Fact]
    public async Task InvokeAsync_Should_CallNextWithoutTarget_When_MessageKindIsNotStorable()
    {
        // arrange
        var middleware = new DispatchOutboxMiddleware();
        var context = new DispatchContext();
        context.Headers.Set(MessageHeaders.MessageKind.Key, MessageKind.Request);
        var nextCalled = false;

        DispatchDelegate next = _ =>
        {
            nextCalled = true;
            return ValueTask.CompletedTask;
        };

        // act
        await middleware.InvokeAsync(context, next);

        // assert
        Assert.True(nextCalled);
        Assert.Null(context.Features.Get<DispatchTargetFeature>());
    }

    [Fact]
    public async Task InvokeAsync_Should_KeepExistingTarget_When_TargetIsAlreadySet()
    {
        // arrange
        var middleware = new DispatchOutboxMiddleware();
        var context = new DispatchContext();
        context.Headers.Set(MessageHeaders.MessageKind.Key, MessageKind.Publish);
        DispatchDelegate existing = _ => ValueTask.CompletedTask;
        context.Features.GetOrSet<DispatchTargetFeature>().Target = existing;

        // act
        await middleware.InvokeAsync(context, _ => ValueTask.CompletedTask);

        // assert
        Assert.Same(existing, context.Features.Get<DispatchTargetFeature>()?.Target);
    }

    [Theory]
    [InlineData(MessageKind.Publish)]
    [InlineData(MessageKind.Send)]
    [InlineData(MessageKind.Reply)]
    [InlineData(MessageKind.Fault)]
    public async Task InvokeAsync_Should_PersistEnvelopeToOutboxAtTerminal_When_MessageKindIsStorable(string kind)
    {
        // arrange
        var outbox = new OutboxIntegrationTests.InMemoryMessageOutbox();
        var services = new ServiceCollection();
        services.AddSingleton<IMessageOutbox>(outbox);
        await using var provider = services.BuildServiceProvider();
        var middleware = new DispatchOutboxMiddleware();
        var envelope = new MessageEnvelope { MessageId = "msg-outbox" };
        var context = new DispatchContext { Services = provider, Envelope = envelope };
        context.Headers.Set(MessageHeaders.MessageKind.Key, kind);

        // act
        await middleware.InvokeAsync(context, RunTarget);

        // assert
        Assert.Same(envelope, Assert.Single(outbox.Envelopes));
    }

    [Fact]
    public async Task InvokeAsync_Should_PersistEnvelopeToCarriedOutbox_When_DispatchCarriesOutbox()
    {
        // arrange
        var registered = new OutboxIntegrationTests.InMemoryMessageOutbox();
        var carried = new OutboxIntegrationTests.InMemoryMessageOutbox();
        var services = new ServiceCollection();
        services.AddSingleton<IMessageOutbox>(registered);
        await using var provider = services.BuildServiceProvider();
        var middleware = new DispatchOutboxMiddleware();
        var envelope = new MessageEnvelope { MessageId = "msg-carried" };
        var context = new DispatchContext { Services = provider, Envelope = envelope };
        context.Headers.Set(MessageHeaders.MessageKind.Key, MessageKind.Publish);
        context.Features.Set<IMessageOutbox>(carried);

        // act
        await middleware.InvokeAsync(context, RunTarget);

        // assert
        Assert.Same(envelope, Assert.Single(carried.Envelopes));
        Assert.Empty(registered.Envelopes);
    }

    [Fact]
    public async Task InvokeAsync_Should_NotPersistBeforeTerminal_When_MessageKindIsStorable()
    {
        // arrange
        var outbox = new OutboxIntegrationTests.InMemoryMessageOutbox();
        var services = new ServiceCollection();
        services.AddSingleton<IMessageOutbox>(outbox);
        await using var provider = services.BuildServiceProvider();
        var middleware = new DispatchOutboxMiddleware();
        var context = new DispatchContext
        {
            Services = provider,
            Envelope = new MessageEnvelope { MessageId = "msg-deferred" }
        };
        context.Headers.Set(MessageHeaders.MessageKind.Key, MessageKind.Publish);

        // act
        await middleware.InvokeAsync(context, _ => ValueTask.CompletedTask);

        // assert
        Assert.Empty(outbox.Envelopes);
    }

    [Fact]
    public async Task InvokeAsync_Should_ThrowEnvelopeNotSet_When_EnvelopeIsNullAtTerminal()
    {
        // arrange
        var middleware = new DispatchOutboxMiddleware();
        var context = new DispatchContext { Envelope = null };
        context.Headers.Set(MessageHeaders.MessageKind.Key, MessageKind.Publish);

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await middleware.InvokeAsync(context, RunTarget));

        // assert
        Assert.Equal("Envelope is not set", exception.Message);
    }

    private static ValueTask RunTarget(IDispatchContext context)
        => context.Features.Get<DispatchTargetFeature>()!.Target!(context);
}
