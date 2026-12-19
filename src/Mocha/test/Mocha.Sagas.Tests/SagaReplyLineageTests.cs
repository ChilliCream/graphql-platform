using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Sagas.Tests;

public sealed class SagaReplyLineageTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Saga_Should_AnswerInTheConversationOfTheRequestWithTheRequestAsCause_When_ItCompletes()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var envelopes = new EnvelopeRecorder();
        var services = new ServiceCollection();
        services.AddInMemorySagas();
        await using var provider = await StartAsync(services, envelopes);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.RequestAsync(new StartLookup(), ct).AsTask().WaitAsync(s_timeout, ct);
        var request = await envelopes.Of<StartLookup>().WaitAsync(s_timeout, ct);
        var reply = await envelopes.Of<LookupCompleted>().WaitAsync(s_timeout, ct);

        // assert
        Assert.NotNull(request.MessageId);
        Assert.Equal(request.ConversationId, reply.ConversationId);
        Assert.Equal(request.MessageId, reply.CausationId);
    }

    [Fact]
    public async Task Saga_Should_AnswerWithTheCompletingMessageAsCause_When_StateWasStoredWithoutTheRequest()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var envelopes = new EnvelopeRecorder();
        var services = new ServiceCollection();
        services.AddInMemorySagas();
        services.AddScoped<ISagaStore>(
            sp => new StoreWithoutRequestLineage(ActivatorUtilities.CreateInstance<InMemorySagaStore>(sp)));
        await using var provider = await StartAsync(services, envelopes);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.RequestAsync(new StartLookup(), ct).AsTask().WaitAsync(s_timeout, ct);
        var request = await envelopes.Of<StartLookup>().WaitAsync(s_timeout, ct);
        var completing = await envelopes.Of<LookupResult>().WaitAsync(s_timeout, ct);
        var reply = await envelopes.Of<LookupCompleted>().WaitAsync(s_timeout, ct);

        // assert
        Assert.NotNull(completing.MessageId);
        Assert.Equal(request.ConversationId, reply.ConversationId);
        Assert.Equal(completing.MessageId, reply.CausationId);
    }

    private static async Task<ServiceProvider> StartAsync(IServiceCollection services, EnvelopeRecorder envelopes)
    {
        services
            .AddMessageBus()
            .AddDiagnosticEventListener(envelopes)
            .AddSaga<LookupSaga>()
            .AddRequestHandler<LookupHandler>()
            .AddInMemory();

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        return provider;
    }

    public sealed class LookupState : SagaStateBase;

    public sealed record StartLookup : IEventRequest<LookupCompleted>;

    public sealed record LookupCompleted;

    public sealed record Lookup : IEventRequest<LookupResult>;

    public sealed record LookupResult;

    public sealed class LookupHandler : IEventRequestHandler<Lookup, LookupResult>
    {
        public ValueTask<LookupResult> HandleAsync(Lookup request, CancellationToken cancellationToken)
            => new(new LookupResult());
    }

    public sealed class LookupSaga : Saga<LookupState>
    {
        protected override void Configure(ISagaDescriptor<LookupState> descriptor)
        {
            descriptor
                .Initially()
                .OnRequest<StartLookup>()
                .StateFactory(_ => new LookupState())
                .Send((_, _) => new Lookup())
                .TransitionTo("Awaiting");

            descriptor.During("Awaiting").OnReply<LookupResult>().TransitionTo("Done");

            descriptor.Finally("Done").Respond(_ => new LookupCompleted());
        }
    }

    private sealed class StoreWithoutRequestLineage(ISagaStore inner) : ISagaStore
    {
        private static readonly HashSet<string> s_added = ["saga-reply-conversation-id", "saga-reply-causation-id"];

        public Task<ISagaTransaction> StartTransactionAsync(CancellationToken cancellationToken)
            => inner.StartTransactionAsync(cancellationToken);

        public Task SaveAsync<T>(Saga saga, T state, CancellationToken cancellationToken)
            where T : SagaStateBase
        {
            var metadata = new Headers();
            metadata.AddRange(state.Metadata.Where(h => !s_added.Contains(h.Key)));
            state.Metadata = metadata;
            return inner.SaveAsync(saga, state, cancellationToken);
        }

        public Task DeleteAsync(Saga saga, Guid id, CancellationToken cancellationToken)
            => inner.DeleteAsync(saga, id, cancellationToken);

        public Task<T?> LoadAsync<T>(Saga saga, Guid id, CancellationToken cancellationToken)
            => inner.LoadAsync<T>(saga, id, cancellationToken);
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
