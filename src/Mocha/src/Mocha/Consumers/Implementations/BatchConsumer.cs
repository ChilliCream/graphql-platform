using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Middlewares;
using Mocha.Threading;

namespace Mocha;

/// <summary>
/// The part of a batch consumer that does not depend on its message type.
/// </summary>
internal abstract class BatchConsumer(Type identity) : Consumer(identity)
{
    public BatchOptions Options { get; private protected set; } = null!;

    /// <summary>
    /// Creates a batch that the records of a stream endpoint join.
    /// </summary>
    public abstract StreamBatch CreateStreamBatch();
}

/// <summary>
/// Consumer adapter for batch event handlers (<see cref="IBatchEventHandler{TEvent}"/>).
/// </summary>
/// <remarks>
/// Uses a TCS-based pattern to hold each per-message pipeline open until the batch handler
/// completes. This preserves existing middleware semantics (ACK, fault, circuit breaker) without
/// any modifications to the middleware chain. Each queue endpoint collects and processes its own
/// batches. On a stream endpoint the batches are built from the records of a partition by the
/// endpoint.
/// </remarks>
internal sealed class BatchConsumer<THandler, TEvent> : BatchConsumer
    where THandler : class, IBatchEventHandler<TEvent>
{
    public BatchConsumer() : base(typeof(THandler)) { }

    private readonly Lock _sync = new();
    private readonly ConcurrentDictionary<ReceiveEndpoint, EndpointBatches> _endpoints = new();
    private TimeProvider _timeProvider = null!;
    private IServiceProvider _applicationServices = null!;
    private ILogger _logger = null!;
    private MessageType? _itemMessageType;
    private bool _disposed;

    protected override void Configure(IConsumerDescriptor descriptor)
    {
        descriptor
            .Name(typeof(THandler).Name)
            .AddRoute(r => r.MessageType(typeof(TEvent)).Kind(InboundRouteKind.Subscribe));
    }

    protected override void OnAfterInitialize(IMessagingSetupContext context)
    {
        base.OnAfterInitialize(context);

        var options = Configuration!.Features.Get<BatchOptions>() ?? new BatchOptions();
        options.Validate();
        Options = options;

        _applicationServices = context.Services.GetRequiredService<IRootServiceProviderAccessor>().ServiceProvider;
        _logger = context.Services.GetRequiredService<ILogger<BatchConsumer<THandler, TEvent>>>();
        _timeProvider = context.Services.GetRequiredService<TimeProvider>();
        _itemMessageType = context.Messages.GetMessageType(typeof(TEvent));
    }

    protected override async ValueTask ConsumeAsync(IConsumeContext context)
    {
        var batchContext = (IBatchConsumeContext<TEvent>)context;
        var handler = context.Services.GetRequiredService<THandler>();
        await handler
            .HandleAsync(batchContext.Message, context.CancellationToken)
            .ConfigureAwait(false);
    }

    public override ValueTask ProcessAsync(IReceiveContext context)
        => context.Endpoint is StreamEndpoint
            ? ProcessRecordAsync(context)
            : ProcessMessageAsync(context);

    private async ValueTask ProcessMessageAsync(IReceiveContext context)
    {
        // we dispose the consume context so the reference is free as soon as we leave consume
        // as then the context will be returned to the pool
        using var batchContext = CreateItemContext(context);

        // force deserialization to keep the work outside of the batch and also verify that
        // the message can be deserialized before adding to the batch
        _ = batchContext.Message;

        var cancellationToken = context.CancellationToken;
        var collector = GetEndpointBatches(context.Endpoint).Collector;
        var entry = await collector.Add(batchContext).ConfigureAwait(false);

        try
        {
            await entry.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (collector.TryRemove(entry))
            {
                throw;
            }

            // A dispatched batch observes the same cancellation and uses the context until it completes.
            await entry.Task.ConfigureAwait(false);
        }
    }

    public override StreamBatch CreateStreamBatch()
        => new StreamBatch<TEvent>(this, RunStreamBatchAsync);

    private async ValueTask ProcessRecordAsync(IReceiveContext context)
    {
        using var recordContext = CreateItemContext(context);

        // A record that cannot be deserialized fails on its own, before it can join a batch.
        _ = recordContext.Message;

        var run = context.Features.GetOrSet<StreamRecordFeature>().Run!;

        if (run is { Batch: StreamBatch<TEvent> batch, HasArrived: false })
        {
            run.HasArrived = true;

            if (batch.TryJoin(recordContext, out var continuation))
            {
                await continuation.ConfigureAwait(false);
                return;
            }

            // It was not waited for, so it runs after the batch.
            await batch.WaitForTurnAsync().ConfigureAwait(false);
        }

        // A record that joins no batch is a batch of its own.
        var single = new MessageBatch<TEvent>(
            [new BufferedEntry<TEvent>(recordContext)],
            Options.MaxBatchSize == 1 ? BatchCompletionMode.Size : BatchCompletionMode.Forced);

        await RunStreamBatchAsync(single, run, context.CancellationToken).ConfigureAwait(false);
    }

    // Throws what the handler threw: the exception policy of a stream sees the failure of the
    // handler.
    private async Task RunStreamBatchAsync(
        MessageBatch<TEvent> batch,
        StreamHandlerRun run,
        CancellationToken cancellationToken)
    {
        using var cancellation = batch.LinkCancellation(cancellationToken);
        cancellation.Token.ThrowIfCancellationRequested();

        _logger.DispatchingBatch(batch.Count, batch.CompletionMode);

        var scope = _applicationServices.CreateAsyncScope();

        try
        {
            var batchContext = CreateBatchContext(batch, scope.ServiceProvider, cancellation.Token);
            batchContext.Features.Set(run);

            await Pipeline(batchContext).ConfigureAwait(false);
        }
        finally
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static ConsumeContext<TEvent> CreateItemContext(IReceiveContext context)
        => context is IConsumeContext consumeContext
            ? new ConsumeContext<TEvent>(consumeContext)
            : throw ThrowHelper.InvalidHandlerContext();

    private BatchConsumeContext<TEvent> CreateBatchContext(
        MessageBatch<TEvent> batch,
        IServiceProvider services,
        CancellationToken cancellationToken)
        => new(
            batch,
            services,
            batch.GetContext(0),
            Guid.NewGuid().ToString(),
            _itemMessageType,
            cancellationToken);

    private EndpointBatches GetEndpointBatches(ReceiveEndpoint endpoint)
    {
        if (_endpoints.TryGetValue(endpoint, out var batches))
        {
            return batches;
        }

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_endpoints.TryGetValue(endpoint, out batches))
            {
                batches = new EndpointBatches(Options, _timeProvider, ProcessBatchAsync);
                _endpoints[endpoint] = batches;
            }

            return batches;
        }
    }

    private async Task ProcessBatchAsync(MessageBatch<TEvent> batch, CancellationToken cancellationToken)
    {
        using var cancellation = batch.LinkCancellation(cancellationToken);
        var batchToken = cancellation.Token;

        try
        {
            batchToken.ThrowIfCancellationRequested();

            _logger.DispatchingBatch(batch.Count, batch.CompletionMode);

            // The batch has no receive scope of its own, so it gets one here, mirroring the scope
            // ReceiveEndpoint creates per receive context. Each consumer attempt then runs in a child scope.
            var scope = _applicationServices.CreateAsyncScope();

            try
            {
                var batchContext = CreateBatchContext(batch, scope.ServiceProvider, batchToken);

                await Pipeline(batchContext).ConfigureAwait(false);

                foreach (var entry in batch.Entries)
                {
                    entry.Complete();
                }
            }
            finally
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception) when (batchToken.IsCancellationRequested)
        {
            foreach (var entry in batch.Entries)
            {
                entry.Cancel();
            }
        }
        catch (Exception ex)
        {
            _logger.BatchHandlerFailed(ex, batch.Count);

            // Each entry gets its own wrapped exception to avoid shared mutation
            foreach (var entry in batch.Entries)
            {
                try
                {
                    entry.Fault(new BatchProcessingException("Batch handler failed.", ex));
                }
                catch (Exception faultEx)
                {
                    _logger.FaultingEntryFailed(faultEx);
                }
            }
        }
    }

    public override ConsumerDescription Describe()
    {
        return new ConsumerDescription(
            Urn,
            Name,
            DescriptionHelpers.GetTypeName(Identity),
            Identity.FullName,
            null,
            true,
            Configuration?.Source);
    }

    public override async ValueTask DisposeAsync()
    {
        EndpointBatches[] endpoints;

        lock (_sync)
        {
            _disposed = true;
            endpoints = [.. _endpoints.Values];
        }

        foreach (var batches in endpoints)
        {
            await batches.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The batch collector, channel and processor of one receive endpoint.
    /// </summary>
    private sealed class EndpointBatches : IAsyncDisposable
    {
        private readonly Channel<MessageBatch<TEvent>> _channel;
        private readonly ChannelProcessor<MessageBatch<TEvent>> _processor;

        public EndpointBatches(
            BatchOptions options,
            TimeProvider timeProvider,
            Func<MessageBatch<TEvent>, CancellationToken, Task> processBatch)
        {
            _channel = Channel.CreateBounded<MessageBatch<TEvent>>(
                new BoundedChannelOptions(options.MaxConcurrentBatches)
                {
                    SingleReader = options.MaxConcurrentBatches == 1
                });

            // The workers outlive the message whose receive pipeline creates them, so they must not
            // capture its execution context (Activity.Current, logger scopes).
            using (ExecutionContext.SuppressFlow())
            {
                _processor = new ChannelProcessor<MessageBatch<TEvent>>(
                    _channel.Reader.ReadAllAsync,
                    processBatch,
                    options.MaxConcurrentBatches);
            }

            Collector = new BatchCollector<TEvent>(options, batch => _channel.Writer.WriteAsync(batch), timeProvider);
        }

        public BatchCollector<TEvent> Collector { get; }

        public async ValueTask DisposeAsync()
        {
            await Collector.DisposeAsync().ConfigureAwait(false);

            _channel.Writer.Complete();
            await _processor.DisposeAsync().ConfigureAwait(false);

            while (_channel.Reader.TryRead(out var batch))
            {
                foreach (var entry in batch.Entries)
                {
                    try
                    {
                        entry.Cancel();
                    }
                    catch
                    {
                        // Best-effort cancellation
                    }
                }
            }
        }
    }
}

internal static partial class Logs
{
    [LoggerMessage(LogLevel.Debug, "Dispatching batch of {BatchSize} messages (mode: {CompletionMode}).")]
    public static partial void DispatchingBatch(this ILogger logger, int batchSize, BatchCompletionMode completionMode);

    [LoggerMessage(LogLevel.Error, "Batch handler failed for batch of {BatchSize} messages.")]
    public static partial void BatchHandlerFailed(this ILogger logger, Exception exception, int batchSize);

    [LoggerMessage(LogLevel.Error, "Failed to fault entry for message.")]
    public static partial void FaultingEntryFailed(this ILogger logger, Exception exception);
}
