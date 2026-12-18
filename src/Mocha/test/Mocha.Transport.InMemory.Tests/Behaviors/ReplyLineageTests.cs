using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;
using Mocha.Middlewares;
using Mocha.Transport.InMemory.Tests.Helpers;

namespace Mocha.Transport.InMemory.Tests.Behaviors;

public sealed class ReplyLineageTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Request_Should_CarryConversationAndCauseOnReply_When_HandlerAnswers()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var envelopes = new EnvelopeRecorder();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.AddDiagnosticEventListener(envelopes);
            b.AddRequestHandler<AskHandler>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var answer = await bus.RequestAsync(new Ask(1), ct);
        var request = await envelopes.Of<Ask>().WaitAsync(s_timeout, ct);
        var reply = await envelopes.Of<Answer>().WaitAsync(s_timeout, ct);

        // assert
        Assert.Equal(new Answer(1), answer);
        Assert.NotNull(request.MessageId);
        Assert.Equal(request.ConversationId, reply.ConversationId);
        Assert.Equal(request.MessageId, reply.CausationId);
    }

    [Fact]
    public async Task Request_Should_CarryConversationAndCauseOnAcknowledgement_When_HandlerHasNoResponse()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var envelopes = new EnvelopeRecorder();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.AddDiagnosticEventListener(envelopes);
            b.AddRequestHandler<TellHandler>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.RequestAsync(new Tell(1), ct);
        var request = await envelopes.Of<Tell>().WaitAsync(s_timeout, ct);
        var reply = await envelopes.Of<AcknowledgedEvent>().WaitAsync(s_timeout, ct);

        // assert
        Assert.NotNull(request.MessageId);
        Assert.Equal(request.ConversationId, reply.ConversationId);
        Assert.Equal(request.MessageId, reply.CausationId);
    }

    [Fact]
    public async Task Request_Should_CarryConversationAndCauseOnFault_When_HandlerThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var envelopes = new EnvelopeRecorder();
        await using var provider = await InMemoryBusFixture.CreateBusAsync(b =>
        {
            b.AddDiagnosticEventListener(envelopes);
            b.AddRequestHandler<FailingAskHandler>();
        });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await Assert.ThrowsAsync<RemoteErrorException>(() => bus.RequestAsync(new Ask(1), ct).AsTask());
        var request = await envelopes.Of<Ask>().WaitAsync(s_timeout, ct);
        var fault = await envelopes.Of<NotAcknowledgedEvent>().WaitAsync(s_timeout, ct);

        // assert
        Assert.NotNull(request.MessageId);
        Assert.Equal(request.ConversationId, fault.ConversationId);
        Assert.Equal(request.MessageId, fault.CausationId);
    }

    public sealed record Ask(int Id) : IEventRequest<Answer>;

    public sealed record Answer(int Id);

    public sealed record Tell(int Id) : IEventRequest;

    public sealed class AskHandler : IEventRequestHandler<Ask, Answer>
    {
        public ValueTask<Answer> HandleAsync(Ask request, CancellationToken cancellationToken)
            => new(new Answer(request.Id));
    }

    public sealed class FailingAskHandler : IEventRequestHandler<Ask, Answer>
    {
        public ValueTask<Answer> HandleAsync(Ask request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("failed");
    }

    public sealed class TellHandler : IEventRequestHandler<Tell>
    {
        public ValueTask HandleAsync(Tell request, CancellationToken cancellationToken) => default;
    }

    private sealed class EnvelopeRecorder : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource<MessageEnvelope>> _envelopes = new();

        public Task<MessageEnvelope> Of<T>() => Source(typeof(T).Name.ToLowerInvariant()).Task;

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery is { Kind: MessageDeliveryKind.Acknowledged, Envelope: { MessageType: { } type } envelope })
            {
                var name = type[(type.LastIndexOfAny(['.', ':']) + 1)..].Replace("-", "");
                Source(name).TrySetResult(envelope);
            }
        }

        private TaskCompletionSource<MessageEnvelope> Source(string name)
            => _envelopes.GetOrAdd(
                name,
                static _ => new TaskCompletionSource<MessageEnvelope>(
                    TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
