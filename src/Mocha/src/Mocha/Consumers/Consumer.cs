using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Base type for executable inbound handlers in the receive pipeline.
/// </summary>
/// <remarks>
/// Consumers encapsulate routing metadata plus a compiled consumer-middleware pipeline around
/// <see cref="ConsumeAsync(IConsumeContext)"/>.
/// Bus setup maps user handler interfaces to concrete consumer implementations
/// (request/send/subscribe/reply), so endpoint execution can treat all inbound work uniformly.
/// </remarks>
public abstract class Consumer
{
    /// <summary>
    /// Creates a consumer that uses the virtual <see cref="Configure(IConsumerDescriptor)"/> method
    /// for descriptor setup.
    /// </summary>
    protected Consumer()
    {
        Identity = GetType();
    }

    protected Consumer(Type identity)
    {
        Identity = identity ?? throw new ArgumentNullException(nameof(identity));
    }

    /// <summary>
    /// Override to configure the consumer descriptor with name, routes, and middleware. Called
    /// during initialization.
    /// </summary>
    /// <param name="descriptor">
    /// The consumer descriptor to configure.
    /// </param>
    protected virtual void Configure(IConsumerDescriptor descriptor) { }

    protected internal ConsumerConfiguration? Configuration { get; private set; }

    /// <summary>
    /// Gets the logical name of this consumer, as set during configuration.
    /// </summary>
    public string Name { get; private set; } = null!;

    /// <summary>
    /// Gets the CLR type that identifies this consumer, typically the handler type it wraps.
    /// </summary>
    public Type Identity { get; }

    /// <summary>
    /// Gets the stable URN identity of this consumer.
    /// </summary>
    public string Urn { get; private set; } = null!;

    private protected ConsumerDelegate Pipeline { get; private set; } = null!;

    /// <summary>
    /// Handles an incoming message after the consume middleware pipeline has completed.
    /// Subclasses must implement this method to define the terminal consumer logic.
    /// </summary>
    /// <remarks>
    /// This method is invoked as the innermost delegate of the compiled consumer middleware
    /// pipeline. All registered consume middlewares will have executed before this method
    /// is called.
    /// </remarks>
    /// <param name="context">
    /// The consume context containing the deserialized message, headers, and services.
    /// </param>
    /// <returns>
    /// A <see cref="ValueTask"/> representing the asynchronous consume operation.
    /// </returns>
    protected abstract ValueTask ConsumeAsync(IConsumeContext context);

    /// <summary>
    /// Executes the compiled consumer middleware pipeline for the given receive context.
    /// </summary>
    /// <param name="context">
    /// The receive context that must also implement <see cref="IConsumeContext"/>.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the context does not implement <see cref="IConsumeContext"/>.
    /// </exception>
    public virtual async ValueTask ProcessAsync(IReceiveContext context)
    {
        if (context is not IConsumeContext handlerContext)
        {
            throw ThrowHelper.InvalidHandlerContext();
        }

        await Pipeline(handlerContext).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs the initialization lifecycle phase for this consumer, creating its configuration,
    /// registering inbound routes, and assigning its name and identity.
    /// </summary>
    /// <remarks>
    /// This method is called once during the messaging runtime build phase. It invokes
    /// <see cref="OnBeforeInitialize"/> and <see cref="OnAfterInitialize"/> hooks, creates the
    /// <see cref="ConsumerConfiguration"/> from the descriptor, and registers all inbound routes
    /// with the router. After this call the consumer is marked as initialized and cannot be
    /// initialized again.
    /// </remarks>
    /// <param name="context">
    /// The setup context providing services, router, and naming conventions.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the consumer has already been initialized, when the configuration is
    /// <see langword="null"/>,
    /// or when the consumer name is <see langword="null"/>.
    /// </exception>
    internal void Initialize(IMessagingSetupContext context)
    {
        AssertUninitialized();

        OnBeforeInitialize(context);

        Configuration = CreateConfiguration(context) ?? throw ThrowHelper.HandlerConfigurationMissing();

        // TODO should we assign a default name in the Action? GetType().Name?
        Name = Configuration.Name ?? throw ThrowHelper.ConsumerNameRequired();
        Urn = MochaUrn.Consumer(context.Host.EffectiveServiceName, Name);

        foreach (var route in Configuration.Routes)
        {
            route.Consumer = this;

            var inboundRoute = new InboundRoute();
            inboundRoute.Initialize(context, route);

            context.Router.AddOrUpdate(inboundRoute);
        }

        OnAfterInitialize(context);

        MarkInitialized();
    }

    protected virtual void OnBeforeInitialize(IMessagingSetupContext context) { }

    protected virtual void OnAfterInitialize(IMessagingSetupContext context) { }

    /// <summary>
    /// Performs the completion lifecycle phase by compiling the consumer middleware pipeline
    /// into a single executable delegate.
    /// </summary>
    /// <remarks>
    /// This method is called after all consumers and transports have been initialized. It
    /// combines global and per-consumer middleware registrations and pipeline modifiers, then
    /// compiles them into the <see cref="ConsumerDelegate"/> used by <see cref="ProcessAsync"/>.
    /// Must be called after <see cref="Initialize"/> has completed.
    /// </remarks>
    /// <param name="context">
    /// The setup context providing services and middleware registrations.
    /// </param>
    internal void Complete(IMessagingSetupContext context)
    {
        // Consumer-specific and global middlewares are compiled once during setup.
        var middlewareFactoryContext = new ConsumerMiddlewareFactoryContext
        {
            Services = context.Services,
            Consumer = this
        };

        Pipeline = MiddlewareCompiler.CompileHandler(
            middlewareFactoryContext,
            HandleAsync,
            [context.GetConsumerMiddlewares(), Configuration!.ConsumerMiddlewares],
            [context.GetConsumerPipelineModifiers(), Configuration.ConsumerPipelineModifiers]);
    }

    // The end of the pipeline, where the brake of a stream endpoint learns that a record was handled.
    private ValueTask HandleAsync(IConsumeContext context)
        => context is IReceiveContext { Endpoint: StreamEndpoint }
            ? HandleRecordAsync(context)
            : ConsumeAsync(context);

    private async ValueTask HandleRecordAsync(IConsumeContext context)
    {
        await ConsumeAsync(context).ConfigureAwait(false);

        if (context.Features.Get<StreamRecordFeature>() is { Run: { } run })
        {
            run.IsHandled = true;
        }
    }

    private bool _isInitialized;

    private void AssertUninitialized()
    {
        if (_isInitialized)
        {
            throw ThrowHelper.HandlerAlreadyInitialized();
        }
    }

    private void MarkInitialized()
    {
        _isInitialized = true;
    }

    /// <summary>
    /// Returns a description of this consumer for diagnostic and visualization purposes.
    /// </summary>
    /// <returns>A <see cref="ConsumerDescription"/> containing the consumer's name, type, and optional saga association.</returns>
    public virtual ConsumerDescription Describe()
    {
        return new ConsumerDescription(
            Urn,
            Name,
            DescriptionHelpers.GetTypeName(Identity),
            Identity.FullName,
            null,
            false,
            Configuration?.Source);
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting
    /// unmanaged resources asynchronously. Override in subclasses to flush or clean up state.
    /// </summary>
    /// <returns>A value task representing the asynchronous dispose operation.</returns>
    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private ConsumerConfiguration CreateConfiguration(IMessagingSetupContext discoveryContext)
    {
        var descriptor = new ConsumerDescriptor(discoveryContext);

        Configure(descriptor);

        discoveryContext.ApplyConfigurations<IConsumerDescriptor>(Identity, descriptor);

        return descriptor.CreateConfiguration();
    }
}

file static class Extensions
{
    public static IReadOnlyList<ConsumerMiddlewareConfiguration> GetConsumerMiddlewares(this IFeatureProvider provider)
    {
        return provider.Features.Get<MiddlewareFeature>()?.HandlerMiddlewares ?? [];
    }

    public static IReadOnlyList<Action<List<ConsumerMiddlewareConfiguration>>> GetConsumerPipelineModifiers(
        this IFeatureProvider provider)
    {
        return provider.Features.Get<MiddlewareFeature>()?.HandlerPipelineModifiers ?? [];
    }
}
