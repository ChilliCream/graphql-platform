using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Text.Json;

namespace HotChocolate.Fusion.Execution.Clients;

public sealed class ISourceSchemaClientTests
{
    [Fact]
    public async Task StartSubscriptionAsync_Should_NotEnumerate_When_ClientImplementsOnlySubscribeAsync()
    {
        // arrange
        var client = new SubscribeOnlyClient();
        ISourceSchemaClient sourceSchemaClient = client;

        // act
        await using var subscription = await sourceSchemaClient.StartSubscriptionAsync(
            context: null!,
            request: default,
            CancellationToken.None);
        var startedAfterStart = client.Started;
        bool hasItem;

        await using (var enumerator = subscription
            .ReadEventsAsync(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken))
        {
            hasItem = await enumerator.MoveNextAsync();

            if (hasItem)
            {
                enumerator.Current.Dispose();
            }
        }

        // assert
        Assert.False(startedAfterStart);
        Assert.True(hasItem);
        Assert.True(client.Started);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_CallSubscribeAsyncOnFirstRead_When_ClientImplementsOnlySubscribeAsync()
    {
        // arrange
        var client = new RecordingClient();
        ISourceSchemaClient sourceSchemaClient = client;
        using var cts = new CancellationTokenSource();

        // act
        await using var subscription = await sourceSchemaClient.StartSubscriptionAsync(
            context: null!,
            request: default,
            cts.Token);
        var callsAfterStart = client.Calls;
        await using var enumerator = subscription
            .ReadEventsAsync(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await enumerator.MoveNextAsync();

        // assert
        Assert.Equal(0, callsAfterStart);
        Assert.Equal(1, client.Calls);
        Assert.Equal(cts.Token, client.ReceivedToken);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_ThrowException_When_ClientThrowsSynchronously()
    {
        // arrange
        ISourceSchemaClient sourceSchemaClient = new ThrowingClient();

        // act
        await using var subscription = await sourceSchemaClient.StartSubscriptionAsync(
            context: null!,
            request: default,
            CancellationToken.None);
        await using var enumerator = subscription
            .ReadEventsAsync(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        var exception = await Record.ExceptionAsync(async () => await enumerator.MoveNextAsync());

        // assert
        Assert.IsType<InvalidOperationException>(exception);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_StopReading_When_TokenIsCancelled()
    {
        // arrange
        ISourceSchemaClient sourceSchemaClient = new SubscribeOnlyClient();
        using var cts = new CancellationTokenSource();
        await using var subscription = await sourceSchemaClient.StartSubscriptionAsync(
            context: null!,
            request: default,
            CancellationToken.None);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        var hasItem = await enumerator.MoveNextAsync();
        enumerator.Current.Dispose();
        await cts.CancelAsync();
        var exception = await Record.ExceptionAsync(async () => await enumerator.MoveNextAsync());

        // assert
        Assert.True(hasItem);
        Assert.IsType<OperationCanceledException>(exception, exactMatch: false);
    }

    private sealed class RecordingClient : ISourceSchemaClient
    {
        public int Calls { get; private set; }

        public CancellationToken ReceivedToken { get; private set; }

        public SourceSchemaClientCapabilities Capabilities => SourceSchemaClientCapabilities.None;

        public IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public IAsyncEnumerable<SourceSchemaBatchResult> ExecuteBatchAsync(
            OperationPlanContext context,
            ImmutableArray<SourceSchemaClientRequest> requests,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            ReceivedToken = cancellationToken;
            return Empty();
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static async IAsyncEnumerable<SourceSchemaResult> Empty()
        {
            await Task.Yield();
            yield break;
        }
    }

    private sealed class ThrowingClient : ISourceSchemaClient
    {
        public SourceSchemaClientCapabilities Capabilities => SourceSchemaClientCapabilities.None;

        public IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public IAsyncEnumerable<SourceSchemaBatchResult> ExecuteBatchAsync(
            OperationPlanContext context,
            ImmutableArray<SourceSchemaClientRequest> requests,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SubscribeOnlyClient : ISourceSchemaClient
    {
        public bool Started { get; private set; }

        public SourceSchemaClientCapabilities Capabilities => SourceSchemaClientCapabilities.None;

        public IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public IAsyncEnumerable<SourceSchemaBatchResult> ExecuteBatchAsync(
            OperationPlanContext context,
            ImmutableArray<SourceSchemaClientRequest> requests,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public async IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Started = true;
            await Task.Yield();

            using var arena = new MemoryArena();
            var payload = """{"data":{"field":"value"}}"""u8.ToArray();

            while (true)
            {
                var document = SourceResultDocument.Parse(arena, payload, payload.Length);
                yield return new SourceSchemaResult(CompactPath.Root, document);
                await Task.Yield();
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
