using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha;

/// <summary>
/// Implements <see cref="IMessageBusBuilder"/> to construct a fully configured
/// <see cref="MessagingRuntime"/> from handlers, sagas, transports, and middleware registrations.
/// </summary>
public partial class MessageBusBuilder : IMessageBusBuilder
{
    private readonly MessagingOptions _messagingOptions = new();

    private readonly Dictionary<Type, MessageType> _messageTypes = [];

    private readonly List<Consumer> _consumers = [];

    private readonly List<Func<Saga>> _sagas = [];

    private readonly HashSet<Type> _defaultSagas = [];

    private readonly List<MessagingTransport> _transports = [];

    private readonly List<IConvention> _conventions = [];

    private readonly HostInfoDescriptor _hostInfoDescriptor = new();

    private readonly List<Action<IServiceProvider, IServiceCollection>> _configureServices = [];
    private readonly List<Action<IFeatureCollection>> _configureFeatures = [];
    private readonly List<Action<IMessagingConfigurationContext>> _configureDescriptorContext = [];

    /// <inheritdoc />
    public IMessageBusBuilder ConfigureServices(Action<IServiceCollection> configure)
    {
        _configureServices.Add((_, services) => configure(services));

        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder ConfigureServices(Action<IServiceProvider, IServiceCollection> configure)
    {
        _configureServices.Add(configure);

        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder ModifyOptions(Action<MessagingOptions> configure)
    {
        configure(_messagingOptions);

        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder ConfigureFeature(Action<IFeatureCollection> configure)
    {
        _configureFeatures.Add(configure);

        return this;
    }

    internal void ConfigureDescriptorContext(Action<IMessagingConfigurationContext> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        _configureDescriptorContext.Add(configure);
    }

    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public IMessageBusBuilder AddHandler<THandler>(
        Action<IConsumerDescriptor>? configure = null)
        where THandler : class, IHandler
    {
        var handlerType = typeof(THandler);
        var existing = _consumers.Find(c => c.Identity == handlerType);

        if (existing is not null)
        {
            if (configure is not null)
            {
                ConfigureDescriptorContext(context =>
                    context.Configurations.Add(handlerType, configure));
            }

            return this;
        }

        Consumer consumer;

        if (typeof(IBatchEventHandler).IsAssignableFrom(typeof(THandler)) && THandler.EventType is not null)
        {
            var consumerType = typeof(BatchConsumer<,>).MakeGenericType(typeof(THandler), THandler.EventType);
            consumer = (Consumer)Activator.CreateInstance(consumerType)!;
        }
        else if (typeof(IConsumer).IsAssignableFrom(typeof(THandler)) && THandler.EventType is not null)
        {
            var consumerType = typeof(ConsumerAdapter<,>).MakeGenericType(typeof(THandler), THandler.EventType);
            consumer = (Consumer)Activator.CreateInstance(consumerType)!;
        }
        else if (THandler.RequestType is not null && THandler.ResponseType is not null)
        {
            var consumerType = typeof(RequestConsumer<,,>).MakeGenericType(
                typeof(THandler),
                THandler.RequestType,
                THandler.ResponseType);

            consumer = (Consumer)Activator.CreateInstance(consumerType)!;
        }
        else if (THandler.RequestType is not null)
        {
            var consumerType = typeof(SendConsumer<,>).MakeGenericType(typeof(THandler), THandler.RequestType);
            consumer = (Consumer)Activator.CreateInstance(consumerType)!;
        }
        else if (THandler.EventType is not null)
        {
            var consumerType = typeof(SubscribeConsumer<,>).MakeGenericType(typeof(THandler), THandler.EventType);
            consumer = (Consumer)Activator.CreateInstance(consumerType)!;
        }
        else
        {
            throw ThrowHelper.InvalidHandlerType();
        }

        AddConsumer(consumer);

        if (configure is not null)
        {
            ConfigureDescriptorContext(context =>
                context.Configurations.Add(handlerType, configure));
        }

        return this;
    }

    public IMessageBusBuilder AddConsumer(Consumer consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);

        if (_consumers.Exists(c => c.Identity == consumer.Identity))
        {
            return this;
        }

        _consumers.Add(consumer);

        return this;
    }
    /// <summary>
    /// Registers a batch event handler with the message bus.
    /// </summary>
    /// <typeparam name="THandler">The batch handler type.</typeparam>
    /// <param name="configure">Optional action to configure batch options.</param>
    /// <returns>The builder instance for method chaining.</returns>
    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public IMessageBusBuilder AddBatchHandler<THandler>(
        Action<BatchOptions>? configure = null)
        where THandler : class, IBatchEventHandler
    {
        var options = new BatchOptions();
        configure?.Invoke(options);

        AddHandler<THandler>(d => d.Extend().Configuration.Features.Set(options));

        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder AddSaga<TSaga>() where TSaga : Saga, new()
    {
        if (_defaultSagas.Add(typeof(TSaga)))
        {
            _sagas.Add(static () => new TSaga());
        }

        return this;
    }

    internal IMessageBusBuilder AddSaga<TSaga>(Func<TSaga> createSaga) where TSaga : Saga
    {
        _sagas.Add(createSaga);
        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder AddMessage<TMessage>()
        where TMessage : notnull
    {
        var runtimeType = typeof(TMessage);

        if (!_messageTypes.ContainsKey(runtimeType))
        {
            _messageTypes.Add(runtimeType, new MessageType(runtimeType));
        }

        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder AddMessage<TMessage>(Action<IMessageTypeDescriptor> configure) where TMessage : notnull
    {
        ArgumentNullException.ThrowIfNull(configure);

        AddMessage<TMessage>();

        ConfigureDescriptorContext(context =>
            context.Configurations.Add(typeof(TMessage), configure));

        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder AddConvention(IConvention convention)
    {
        ArgumentNullException.ThrowIfNull(convention);

        _conventions.Add(convention);

        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder AddTransport<TTransport>(TTransport transport) where TTransport : MessagingTransport
    {
        _transports.Add(transport);

        return this;
    }

    /// <inheritdoc />
    public IMessageBusBuilder Host(Action<IHostInfoDescriptor> configure)
    {
        configure(_hostInfoDescriptor);

        return this;
    }

    private static void AddCoreServices(IServiceCollection services, IServiceProvider applicationServices)
    {
        services.AddSingleton<IRootServiceProviderAccessor>(new RootServiceProviderAccessor(applicationServices));

        var router = new MessageRouter();
        services.AddSingleton<IMessageRouter>(router);

        var endpointRouter = new EndpointRouter();
        services.AddSingleton<IEndpointRouter>(endpointRouter);

        foreach (var typeInfoResolver in applicationServices.GetServices<IJsonTypeInfoResolver>())
        {
            services.AddSingleton(typeInfoResolver);
        }

        var factories = applicationServices.GetServices<IMessageSerializerFactory>().ToList();

        foreach (var factory in factories)
        {
            services.AddSingleton(factory);
        }

        if (factories.All(f => f.ContentType != MessageContentType.Json))
        {
            services.AddSingleton<IMessageSerializerFactory, JsonMessageSerializerFactory>();
        }

        services.AddSingleton<IMessageSerializerRegistry, MessageSerializerRegistry>();
        services.AddSingleton<IMessageTypeRegistry, MessageTypeRegistry>();

        var sagaStateSerializerFactory = applicationServices.GetService<ISagaStateSerializerFactory>();
        if (sagaStateSerializerFactory is { })
        {
            services.AddSingleton(sagaStateSerializerFactory);
        }
        else
        {
            services.AddSingleton<ISagaStateSerializerFactory, JsonSagaStateSerializerFactory>();
        }

        var loggerFactory = applicationServices.GetRequiredService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
        services.AddSingleton(loggerFactory);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));

        var listeners = applicationServices.GetServices<IMessagingDiagnosticEventListener>().ToArray();

        IMessagingDiagnosticEvents diagnosticEvents = listeners.Length switch
        {
            0 => NoopMessagingDiagnosticEvents.Instance,
            1 => listeners[0],
            _ => new AggregateMessagingDiagnosticEvents(listeners)
        };

        services.AddSingleton(diagnosticEvents);

        var observers = listeners
            .OfType<IMessageDeliveryObserver>()
            .Distinct<IMessageDeliveryObserver>(ReferenceEqualityComparer.Instance)
            .ToArray();
        if (observers.Length > 0)
        {
            services.AddSingleton(sp => new MessageDeliveryObservers(
                observers,
                sp.GetRequiredService<IHostInfo>(),
                sp.GetRequiredService<ILogger<MessageDeliveryObservers>>()));
        }

        var naming = applicationServices.GetService<IBusNamingConventions>();

        if (naming is not null)
        {
            services.AddSingleton(naming);
        }
        else
        {
            services.AddSingleton<IBusNamingConventions, DefaultNamingConventions>();
        }

        var responseManager = applicationServices.GetRequiredService<DeferredResponseManager>();
        services.AddSingleton(responseManager);

        var pooling = applicationServices.GetRequiredService<IMessagingPools>();
        services.AddSingleton(pooling);

        var timeProvider = applicationServices.GetService<TimeProvider>() ?? TimeProvider.System;
        services.AddSingleton(timeProvider);
    }

    /// <summary>
    /// Builds and returns a fully configured <see cref="MessagingRuntime"/> from all registered
    /// handlers, sagas, transports, message types, and middleware.
    /// </summary>
    /// <remarks>
    /// The build proceeds through the following ordered phases:
    /// <list type="number">
    ///   <item>
    ///     <description>
    ///       <strong>Init</strong> - Registers core services; initializes message types from
    ///       descriptors; initializes sagas (before consumers because saga consumers depend on saga
    ///       state); initializes consumers; initializes transports.
    ///     </description>
    ///   </item>
    ///   <item>
    ///     <description>
    ///       <strong>Discover topology</strong> - Connects outbound routes without endpoints and
    ///       lets transports discover endpoints.
    ///     </description>
    ///   </item>
    ///   <item>
    ///     <description>
    ///       <strong>Complete</strong> - Completes message types; compiles consumer middleware
    ///       pipelines; completes outbound and inbound routes.
    ///     </description>
    ///   </item>
    ///   <item>
    ///     <description>
    ///       <strong>Finalize</strong> - Completes and finalizes transports; creates and returns
    ///       the <see cref="MessagingRuntime"/>.
    ///     </description>
    ///   </item>
    /// </list>
    /// </remarks>
    /// <param name="applicationServices">
    /// The application-level service provider used to resolve shared services (for example,
    /// logging, serializer factories, and the deferred response manager).
    /// </param>
    /// <returns>
    /// A fully initialized <see cref="MessagingRuntime"/> ready to dispatch and receive messages.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a handler type is not a valid event, request, or send handler, or when consumer
    /// creation fails during the build.
    /// </exception>
    public MessagingRuntime Build(IServiceProvider applicationServices)
    {
        var servicesCollection = new ServiceCollection();
        AddCoreServices(servicesCollection, applicationServices);

        foreach (var configure in _configureServices)
        {
            configure(applicationServices, servicesCollection);
        }

        var responseManager = applicationServices.GetRequiredService<DeferredResponseManager>();

        var consumerList = new List<Consumer>
        {
            new ReplyConsumer(responseManager)
        };

        foreach (var consumer in _consumers)
        {
            consumerList.Add(consumer);
        }

        var sagas = new List<Saga>();
        var sagaTypes = new HashSet<Type>();
        foreach (var createSaga in _sagas)
        {
            var saga = createSaga() ?? throw ThrowHelper.NullSagaFactoryResult();
            if (!sagaTypes.Add(saga.GetType()))
            {
                throw ThrowHelper.DuplicateSagaFactory(saga.GetType());
            }

            consumerList.Add(saga.Consumer);
            sagas.Add(saga);
        }

        var consumers = consumerList.ToImmutableArray();
        var transports = _transports.ToImmutableArray();

        servicesCollection.AddSingleton(new RegisteredConsumers(consumers));

        var hostConfiguration = _hostInfoDescriptor.CreateConfiguration();
        var host = HostInfoFactory.From(hostConfiguration);

        servicesCollection.AddSingleton<IHostInfo>(host);
        servicesCollection.AddSingleton<IReadOnlyMessagingOptions>(_messagingOptions);
        var lazyRuntime = new LazyMessagingRuntime();
        servicesCollection.AddSingleton<ILazyMessagingRuntime>(lazyRuntime);

        var features = new FeatureCollection();
        servicesCollection.AddSingleton<IFeatureCollection>(features);
        features.Set(new MessagingConfigurationFeature(new MessagingConfigurationContainer()));

        var services = servicesCollection.BuildServiceProvider();

        var router = services.GetRequiredService<IMessageRouter>();
        var endpointRouter = services.GetRequiredService<IEndpointRouter>();
        var messageRegistry = services.GetRequiredService<IMessageTypeRegistry>();
        var naming = services.GetRequiredService<IBusNamingConventions>();

        foreach (var configure in _configureFeatures)
        {
            configure(features);
        }

        if (_messagingOptions.IsAotCompatible && features.Get<NestedMessageTypeFeature>() is not null)
        {
            throw ThrowHelper.NestedMessageTypesRequireReflection();
        }

        var middlewareFeature = new MiddlewareFeature(
            [.. _dispatchMiddlewares],
            [.. _dispatchModifiers],
            [.. _receiveMiddlewares],
            [.. _receiveModifiers],
            [.. _handlerMiddlewares],
            [.. _handlerModifiers]);
        features.Set(middlewareFeature);

        var conventions = new ConventionRegistry([.. _conventions, MessageTypePostConfigureConvention.Instance]);

        var setupContext = new MessagingSetupContext
        {
            Services = services,
            Naming = naming,
            Consumers = consumers.ToImmutableHashSet(),
            Transports = transports,
            Host = host,
            Features = features,
            Router = router,
            Endpoints = endpointRouter,
            Messages = messageRegistry,
            Conventions = conventions
        };

        foreach (var configure in _configureDescriptorContext)
        {
            configure(setupContext);
        }

        foreach (var messageType in _messageTypes.Values)
        {
            messageType.Initialize(setupContext);
            messageRegistry.AddMessageType(messageType);
        }

        foreach (var saga in sagas)
        {
            saga.Initialize(setupContext);
        }

        foreach (var consumer in consumers)
        {
            consumer.Initialize(setupContext);
        }

        foreach (var transport in _transports)
        {
            setupContext.Transport = transport;
            transport.Initialize(setupContext);
        }

        ValidateDefaultTransports(transports);

        setupContext.Transport = null;

        // after we initialized the transport, we connect all outbound routes that have an URI
        // but no endpoint.
        foreach (var route in router.OutboundRoutes)
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (route.Endpoint is null && route.Destination is not null)
            {
                var endpoint = setupContext.Endpoints.GetOrCreate(setupContext, route.Destination);
                route.ConnectEndpoint(setupContext, endpoint);
            }
        }

        foreach (var transport in _transports)
        {
            setupContext.Transport = transport;
            transport.DiscoverEndpoints(setupContext);
        }

        setupContext.Transport = null;

        // message types can be discovered during completion - hence the copy
        foreach (var messageType in messageRegistry.MessageTypes.ToList())
        {
            if (!messageType.IsCompleted)
            {
                messageType.Complete(setupContext);
            }
        }

        foreach (var handler in consumers)
        {
            handler.Complete(setupContext);
        }

        foreach (var route in router.OutboundRoutes)
        {
            if (!route.IsCompleted)
            {
                route.Complete(setupContext);
            }
        }

        ValidateInboundRoutesAreBound(setupContext);

        foreach (var route in router.InboundRoutes)
        {
            if (!route.IsCompleted)
            {
                route.Complete(setupContext);
            }
        }

        foreach (var transport in _transports)
        {
            setupContext.Transport = transport;

            transport.Complete(setupContext);
            transport.Finalize(setupContext);
        }

        setupContext.Transport = null;

        // the address of an endpoint exists once the transport has completed it
        foreach (var saga in sagas)
        {
            saga.Complete(setupContext);
        }

        // The configuration container is setup scratch state; remove it before the features are sealed into the runtime.
        features.Remove<MessagingConfigurationFeature>();

        var runtime = new MessagingRuntime(
            services,
            _messagingOptions,
            naming,
            conventions,
            consumers.ToImmutableHashSet(),
            transports,
            messageRegistry,
            host,
            router,
            endpointRouter,
            features.ToReadOnly());

        lazyRuntime.Runtime = runtime;

        return runtime;
    }
}
