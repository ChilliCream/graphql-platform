using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Features;
using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Base class for receive endpoints that consume messages from a transport source and
/// execute them through a compiled receive middleware pipeline.
/// </summary>
/// <remarks>
/// Follows a strict lifecycle: <see cref="Initialize"/> -> <see cref="DiscoverTopology"/> ->
/// <see cref="Complete"/> -> <see cref="StartAsync"/> -> <see cref="StopAsync"/>.
/// The receive pipeline is compiled during <see cref="Complete"/> from transport-level and
/// endpoint-level middleware configurations. Each incoming message is processed inside a
/// scoped <see cref="IServiceProvider"/>, and the <see cref="ReceiveContext"/> is pooled for
/// allocation efficiency.
/// </remarks>
/// <param name="transport">The messaging transport that this endpoint receives messages from.</param>
public abstract class ReceiveEndpoint(MessagingTransport transport) : IReceiveEndpoint, IFeatureProvider
{
    private ReceiveDelegate _pipeline = null!;

    private RuntimeState? _runtimeState;

    private readonly Lock _deliveryLock = new();
    private CancellationTokenSource _discard = new();
    private DeliveryToken? _deliveryToken;
    private TaskCompletionSource? _deliveriesEnded;
    private int _runningDeliveries;
    private bool _isDiscarding;

    /// <summary>
    /// Gets the endpoint configuration that was applied during initialization.
    /// </summary>
    protected ReceiveEndpointConfiguration Configuration { get; private set; } = null!;

    /// <summary>
    /// Gets the messaging transport that this endpoint receives messages from.
    /// </summary>
    public MessagingTransport Transport => transport;

    /// <summary>
    /// Gets a value indicating whether this endpoint has been initialized.
    /// </summary>
    public bool IsInitialized { get; protected set; }

    /// <summary>
    /// Gets a value indicating whether this endpoint has completed its configuration phase.
    /// </summary>
    /// <remarks>
    /// Once completed, the receive pipeline is compiled and the endpoint is ready to be started.
    /// </remarks>
    public bool IsCompleted { get; protected set; }

    /// <summary>
    /// Gets a value indicating whether this endpoint is currently started and able to process messages.
    /// </summary>
    public bool IsStarted { get; protected set; }

    /// <summary>
    /// Gets the unique name of this receive endpoint.
    /// </summary>
    public string Name { get; protected set; } = null!;

    /// <summary>
    /// Gets the topology resource that represents the source from which messages are consumed.
    /// </summary>
    public TopologyResource Source { get; protected set; } = null!;

    /// <summary>
    /// Gets the transport-specific address of this receive endpoint.
    /// </summary>
    public Uri Address { get; protected set; } = null!;

    /// <summary>
    /// Gets the stable URN identity of this receive endpoint.
    /// </summary>
    public string Urn { get; private set; } = null!;

    /// <summary>
    /// Gets the classification of this receive endpoint.
    /// </summary>
    public ReceiveEndpointKind Kind { get; protected set; }

    /// <summary>
    /// Gets the feature collection associated with this endpoint for storing extensibility data.
    /// </summary>
    public IFeatureCollection Features { get; } = new FeatureCollection();

    /// <summary>
    /// Gets a value indicating whether <see cref="RedeliverAsync"/> of this endpoint can run its
    /// pipeline for a message that it did not take from its source.
    /// </summary>
    public virtual bool SupportsRedelivery => false;

    /// <summary>
    /// Processes a single incoming message through the receive pipeline.
    /// </summary>
    /// <remarks>
    /// Allocates a scoped <see cref="IServiceProvider"/>, retrieves a pooled
    /// <see cref="ReceiveContext"/>, configures it via <paramref name="configure"/>, and
    /// executes the compiled middleware pipeline. Exceptions that escape the pipeline are
    /// logged at the Critical level unless message processing was cancelled. While the running host
    /// discards its messages, the pipeline does not run and a delivery that the discard cancels
    /// returns normally, so that the transport settles it.
    /// </remarks>
    /// <typeparam name="TState">The type of caller-provided state passed to the configure action.</typeparam>
    /// <param name="configure">
    /// A callback that populates the <see cref="ReceiveContext"/> with transport-specific
    /// message data (envelope, body, headers, etc.) before the pipeline runs.
    /// </param>
    /// <param name="state">Caller-provided state forwarded to <paramref name="configure"/>.</param>
    /// <param name="cancellationToken">Token to signal cancellation of message processing.</param>
    public ValueTask ExecuteAsync<TState>(
        Action<ReceiveContext, TState> configure,
        TState state,
        CancellationToken cancellationToken)
        => RunDeliveryAsync(configure, state, discarded: null, cancellationToken);

    /// <summary>
    /// Runs the receive pipeline of this endpoint once more for a message, for one consumer only.
    /// </summary>
    /// <param name="envelope">The message, which is not changed.</param>
    /// <param name="consumer">The only consumer that receives the message.</param>
    /// <param name="deliveryId">The id of this delivery in the delivery events.</param>
    /// <param name="cancellationToken">Token to signal cancellation of message processing.</param>
    /// <returns>A task that completes when the pipeline has ended.</returns>
    /// <exception cref="NotSupportedException">
    /// The transport cannot deliver a message to one consumer again.
    /// </exception>
    /// <exception cref="InvalidOperationException">The endpoint is not started.</exception>
    /// <exception cref="ArgumentException">The consumer has no route at this endpoint.</exception>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled, or <see cref="IMessagingRuntime.ClearMessagesAsync"/> skipped or
    /// cancelled the delivery.
    /// </exception>
    public async ValueTask RedeliverAsync(
        MessageEnvelope envelope,
        Consumer consumer,
        string deliveryId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(consumer);
        ArgumentNullException.ThrowIfNull(deliveryId);

        if (!SupportsRedelivery)
        {
            throw ThrowHelper.TransportCannotRedeliver(Transport.Name);
        }

        if (!IsStarted)
        {
            throw ThrowHelper.ReceiveEndpointNotStarted(Name);
        }

        var router = _runtimeState!.LazyRuntime.Runtime.Router;

        if (!router.GetInboundByEndpoint(this).Any(route => route.Consumer == consumer))
        {
            throw ThrowHelper.ConsumerNotRoutedToEndpoint(consumer.Name, Name, nameof(consumer));
        }

        var discarded = new StrongBox<bool>();

        await RunDeliveryAsync(
                static (context, state) =>
                {
                    // The pipeline writes into the headers of its envelope.
                    context.SetEnvelope(new MessageEnvelope(state.envelope));
                    context.Features.GetOrSet<ReceiveDeliveryFeature>().DeliveryId =
                        state.deliveryId;
                    context.Features.GetOrSet<ReceiveConsumerFeature>().TargetConsumer =
                        state.consumer;
                },
                (envelope, consumer, deliveryId),
                discarded,
                cancellationToken)
            .ConfigureAwait(false);

        if (discarded.Value)
        {
            throw ThrowHelper.RedeliveryDiscarded();
        }
    }

    private async ValueTask RunDeliveryAsync<TState>(
        Action<ReceiveContext, TState> configure,
        TState state,
        StrongBox<bool>? discarded,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryBeginDelivery(cancellationToken, out var delivery))
        {
            discarded?.Value = true;

            return;
        }

        try
        {
            var logger = _runtimeState!.Logger;
            var services = _runtimeState!.ServiceProvider;
            var pools = _runtimeState.Pools;
            var lazyRuntime = _runtimeState.LazyRuntime;

            var scope = services.CreateAsyncScope();

            try
            {
                var context = pools.ReceiveContext.Get();
                try
                {
                    context.Initialize(
                        scope.ServiceProvider,
                        this,
                        lazyRuntime.Runtime,
                        delivery.Token);

                    configure(context, state);

                    var accessor = scope.ServiceProvider
                        .GetRequiredService<ConsumeContextAccessor>();
                    accessor.Context = context;

                    await _pipeline(context).ConfigureAwait(false);
                }
                catch (Exception) when (delivery.IsDiscarded
                    && !cancellationToken.IsCancellationRequested)
                {
                    // The discard cancelled the delivery, so the transport settles it like a
                    // handled one.
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // exceptions should technically never bubble up here.
                    using var _ = logger.BeginMessageScope(LogLevel.Critical, context);
                    logger.LogCritical(ex, "Error processing message");
                    throw;
                }
                finally
                {
                    var accessor = scope.ServiceProvider
                        .GetRequiredService<ConsumeContextAccessor>();
                    accessor.Context = null;
                    pools.ReceiveContext.Return(context);
                }
            }
            finally
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            discarded?.Value = delivery.IsDiscarded;

            EndDelivery(delivery);
        }
    }

    /// <summary>
    /// Cancels the running deliveries and runs no new one until <see cref="EndDiscard"/> is called.
    /// </summary>
    /// <returns>A task that completes when the cancellation callbacks have run.</returns>
    internal Task BeginDiscardAsync()
    {
        lock (_deliveryLock)
        {
            _isDiscarding = true;

            // CancelAsync runs the callbacks of the handlers on the thread pool, outside the lock.
            return _discard.CancelAsync();
        }
    }

    /// <summary>
    /// Returns a task that completes when no delivery runs.
    /// </summary>
    internal Task WaitForDeliveriesAsync(CancellationToken cancellationToken)
    {
        lock (_deliveryLock)
        {
            if (_runningDeliveries == 0)
            {
                return Task.CompletedTask;
            }

            _deliveriesEnded ??= new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

            return _deliveriesEnded.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Runs new deliveries again. A delivery that still runs stays cancelled.
    /// </summary>
    internal void EndDiscard()
    {
        DeliveryToken? unused;

        lock (_deliveryLock)
        {
            _discard = new CancellationTokenSource();
            unused = RetireDeliveryTokenUnsafe();
            _isDiscarding = false;
        }

        unused?.Dispose();
    }

    private bool TryBeginDelivery(
        CancellationToken transportToken,
        [NotNullWhen(true)] out DeliveryToken? delivery)
    {
        DeliveryToken? unused = null;

        lock (_deliveryLock)
        {
            if (_isDiscarding)
            {
                delivery = null;
                return false;
            }

            if (_deliveryToken is null || _deliveryToken.TransportToken != transportToken)
            {
                unused = RetireDeliveryTokenUnsafe();
                _deliveryToken = new DeliveryToken(transportToken, _discard.Token);
            }

            delivery = _deliveryToken;
            delivery.RunningDeliveries++;
            _runningDeliveries++;
        }

        unused?.Dispose();
        return true;
    }

    private void EndDelivery(DeliveryToken delivery)
    {
        bool isUnused;
        TaskCompletionSource? ended = null;

        lock (_deliveryLock)
        {
            isUnused = --delivery.RunningDeliveries == 0 && delivery != _deliveryToken;

            if (--_runningDeliveries == 0)
            {
                ended = _deliveriesEnded;
                _deliveriesEnded = null;
            }
        }

        // Disposing waits for a running cancellation callback, which can need the lock.
        if (isUnused)
        {
            delivery.Dispose();
        }

        ended?.TrySetResult();
    }

    /// <summary>
    /// Stops handing out the current delivery token. Returns it when the caller has to dispose it,
    /// because no delivery holds it.
    /// </summary>
    private DeliveryToken? RetireDeliveryTokenUnsafe()
    {
        var retired = _deliveryToken;
        _deliveryToken = null;

        return retired is { RunningDeliveries: 0 } ? retired : null;
    }

    /// <summary>
    /// Initializes the endpoint by applying conventions and storing the configuration.
    /// </summary>
    /// <remarks>
    /// Must be called exactly once before any other lifecycle method. Applies the transport
    /// conventions to the configuration, sets the endpoint name and kind, and delegates to
    /// <see cref="OnInitialize"/> for transport-specific initialization logic.
    /// </remarks>
    /// <param name="context">The messaging configuration context providing access to services and conventions.</param>
    /// <param name="configuration">The receive endpoint configuration to apply.</param>
    /// <exception cref="InvalidOperationException">Thrown if the endpoint has already been initialized or if the configuration name is <see langword="null"/>.</exception>
    public void Initialize(IMessagingConfigurationContext context, ReceiveEndpointConfiguration configuration)
    {
        AssertUninitialized();

        Transport.Routing.ConfigureEndpoint(context, configuration);
        Transport.Conventions.Configure(context, Transport, configuration);

        Configuration = configuration;
        Kind = configuration.Kind;
        Name = configuration.Name ?? throw ThrowHelper.EndpointNameRequired();
        Urn = MochaUrn.ReceiveEndpoint(context.Host.EffectiveServiceName, Transport.Schema, Transport.Name, Name);
        configuration.Features.CopyTo(Features);

        OnInitialize(context, Configuration);

        MarkInitialized();
    }

    /// <summary>
    /// When overridden in a derived class, performs transport-specific initialization logic.
    /// </summary>
    /// <param name="context">The messaging configuration context.</param>
    /// <param name="configuration">The receive endpoint configuration that has been applied.</param>
    protected abstract void OnInitialize(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration);

    /// <summary>
    /// Runs topology discovery conventions to resolve the source resources for this endpoint.
    /// </summary>
    /// <param name="context">The messaging configuration context used for topology discovery.</param>
    public void DiscoverTopology(IMessagingConfigurationContext context)
    {
        OnDiscoverTopology(context, Configuration);

        Transport.Routing.DiscoverTopology(context, this, Configuration);
    }

    /// <summary>
    /// When overridden in a derived class, ensures the endpoint's own backing resource exists before
    /// the topology conventions run.
    /// </summary>
    /// <param name="context">The messaging configuration context.</param>
    /// <param name="configuration">The receive endpoint configuration.</param>
    protected virtual void OnDiscoverTopology(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    { }

    /// <summary>
    /// Finalizes the endpoint configuration by compiling the receive pipeline and resolving
    /// error and skipped dispatch endpoints.
    /// </summary>
    /// <remarks>
    /// After this method returns, the endpoint address is resolved, the error and skipped
    /// dispatch endpoints are created if configured, and the middleware pipeline is compiled
    /// from both transport-level and endpoint-level middleware registrations. The endpoint
    /// is then ready to be started.
    /// </remarks>
    /// <param name="context">The messaging configuration context.</param>
    public void Complete(IMessagingConfigurationContext context)
    {
        OnComplete(context, Configuration);

        Address ??= new UriBuilder { Scheme = Transport.Schema, Path = Name }.Uri;

        var faultFeature = Features.Get<ReceiveFaultEndpointFeature>();
        if (faultFeature is { Endpoint: null, Address: { } faultAddress })
        {
            faultFeature.Endpoint = context.Endpoints.GetOrCreate(context, faultAddress);
        }

        var skippedFeature = Features.Get<ReceiveSkippedEndpointFeature>();
        if (skippedFeature is { Endpoint: null, Address: { } skippedAddress })
        {
            skippedFeature.Endpoint = context.Endpoints.GetOrCreate(context, skippedAddress);
        }

        _pipeline = MiddlewareCompiler.CompileReceive(
            new ReceiveMiddlewareFactoryContext
            {
                Services = context.Services,
                Endpoint = this,
                Transport = Transport
            },
            DefaultPipeline,
            [transport.GetReceiveMiddlewares(), Configuration.ReceiveMiddlewares],
            [transport.GetReceivePipelineModifiers(), Configuration.ReceivePipelineModifiers]);
        IsCompleted = true;
    }

    /// <summary>
    /// When overridden in a derived class, performs transport-specific completion logic before
    /// the pipeline is compiled.
    /// </summary>
    /// <param name="context">The messaging configuration context.</param>
    /// <param name="configuration">The receive endpoint configuration.</param>
    protected virtual void OnComplete(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    { }

    /// <summary>
    /// Starts this endpoint, enabling it to begin receiving and processing messages.
    /// </summary>
    /// <remarks>
    /// Resolves runtime services (logger, context pool, application service provider) and
    /// delegates to <see cref="OnStartAsync"/> for transport-specific startup.
    /// This method is idempotent; calling it on an already-started endpoint is a no-op.
    /// </remarks>
    /// <param name="context">The messaging runtime context providing access to runtime services.</param>
    /// <param name="cancellationToken">Token to signal cancellation of the start operation.</param>
    public async ValueTask StartAsync(IMessagingRuntimeContext context, CancellationToken cancellationToken)
    {
        if (IsStarted)
        {
            return;
        }

        var logger = context.Services.GetRequiredService<ILogger<ReceiveEndpoint>>();
        var contextPool = context.Services.GetRequiredService<IMessagingPools>();
        var appServices = context.Services.GetRequiredService<IRootServiceProviderAccessor>().ServiceProvider;
        var lazyRuntime = context.Services.GetRequiredService<ILazyMessagingRuntime>();

        _runtimeState = new RuntimeState
        {
            Logger = logger,
            Pools = contextPool,
            ServiceProvider = appServices,
            LazyRuntime = lazyRuntime
        };

        await OnStartAsync(context, cancellationToken).ConfigureAwait(false);

        IsStarted = true;
    }

    /// <summary>
    /// Stops this endpoint, ceasing message consumption and releasing runtime resources.
    /// </summary>
    /// <remarks>
    /// Delegates to <see cref="OnStopAsync"/> for transport-specific shutdown. This method is
    /// idempotent; calling it on an already-stopped endpoint is a no-op.
    /// </remarks>
    /// <param name="context">The messaging runtime context.</param>
    /// <param name="cancellationToken">Token to signal cancellation of the stop operation.</param>
    public async ValueTask StopAsync(IMessagingRuntimeContext context, CancellationToken cancellationToken)
    {
        if (!IsStarted)
        {
            return;
        }

        await OnStopAsync(context, cancellationToken).ConfigureAwait(false);

        IsStarted = false;
    }

    /// <summary>
    /// When overridden in a derived class, performs transport-specific startup logic
    /// such as opening connections or subscribing to queues.
    /// </summary>
    /// <param name="context">The messaging runtime context.</param>
    /// <param name="cancellationToken">Token to signal cancellation of the start operation.</param>
    protected abstract ValueTask OnStartAsync(IMessagingRuntimeContext context, CancellationToken cancellationToken);

    /// <summary>
    /// When overridden in a derived class, performs transport-specific shutdown logic
    /// such as closing connections or unsubscribing from queues. Releasing the resources of the endpoint,
    /// including temporary broker resources, must not depend on <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="context">The messaging runtime context.</param>
    /// <param name="cancellationToken">
    /// A token that bounds the wait for running handlers. It can already be canceled.
    /// </param>
    protected abstract ValueTask OnStopAsync(IMessagingRuntimeContext context, CancellationToken cancellationToken);

    private void AssertUninitialized()
    {
        Debug.Assert(!IsInitialized, "The type must be uninitialized.");

        if (IsInitialized)
        {
            throw ThrowHelper.EndpointAlreadyInitialized();
        }
    }

    /// <summary>
    /// Marks this endpoint as initialized, enabling subsequent lifecycle transitions.
    /// </summary>
    public void MarkInitialized()
    {
        IsInitialized = true;
    }

    /// <summary>
    /// Creates a read-only description of this endpoint for diagnostic or introspection purposes.
    /// </summary>
    /// <returns>
    /// A <see cref="ReceiveEndpointDescription"/> containing the endpoint name, kind, address,
    /// and source address.
    /// </returns>
    public ReceiveEndpointDescription Describe()
    {
        return new ReceiveEndpointDescription(Urn, Name, Kind, Address?.ToString(), Source?.Address?.ToString());
    }

    private static async ValueTask DefaultPipeline(IReceiveContext context)
    {
        // The parsing feature has to live on the receive context so consumer attempts, which run
        // on clones that fall back to the receive context's features, share one lazily deserialized message.
        context.Features.GetOrSet<MessageParsingFeature>();

        var feature = context.Features.GetOrSet<ReceiveConsumerFeature>();
        var consumers = feature.Consumers;

        // Only here is the set complete: a middleware behind the routing can still add a consumer.
        if (consumers.Count == 0)
        {
            context.ReportDelivery(MessageDeliveryKind.NoConsumerMatched);
        }

        foreach (var consumer in consumers)
        {
            try
            {
                feature.CurrentConsumer = consumer;
                await consumer.ProcessAsync(context).ConfigureAwait(false);
                feature.MessageConsumed = true;
            }
            catch
            {
                feature.FailedConsumer = consumer;
                throw;
            }
            finally
            {
                feature.CurrentConsumer = null;
            }
        }
    }

    private sealed class RuntimeState
    {
        public required ILogger Logger { get; init; }
        public required IMessagingPools Pools { get; init; }
        public required IServiceProvider ServiceProvider { get; init; }
        public required ILazyMessagingRuntime LazyRuntime { get; init; }
    }

    /// <summary>
    /// The token of the deliveries that a transport runs with the same token. It is cancelled by
    /// that token or by a discard.
    /// </summary>
    // The deliveries share one linked source, so that a delivery does not allocate its own.
    private sealed class DeliveryToken : IDisposable
    {
        private readonly CancellationTokenSource _source;
        private readonly CancellationToken _discardToken;

        public DeliveryToken(CancellationToken transportToken, CancellationToken discardToken)
        {
            TransportToken = transportToken;
            _discardToken = discardToken;
            _source = CancellationTokenSource.CreateLinkedTokenSource(transportToken, discardToken);
            Token = _source.Token;
        }

        public CancellationToken TransportToken { get; }

        public CancellationToken Token { get; }

        public bool IsDiscarded => _discardToken.IsCancellationRequested;

        public int RunningDeliveries { get; set; }

        public void Dispose() => _source.Dispose();
    }
}

file static class Extensions
{
    public static IReadOnlyList<ReceiveMiddlewareConfiguration> GetReceiveMiddlewares(this IFeatureProvider provider)
    {
        return provider.Features.Get<MiddlewareFeature>()?.ReceiveMiddlewares ?? [];
    }

    public static IReadOnlyList<Action<List<ReceiveMiddlewareConfiguration>>> GetReceivePipelineModifiers(
        this IFeatureProvider provider)
    {
        return provider.Features.Get<MiddlewareFeature>()?.ReceivePipelineModifiers ?? [];
    }
}
