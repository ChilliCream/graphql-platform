using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha;

/// <summary>
/// Provides extension methods for configuring the message bus through the host builder, including handlers, sagas, services, and options.
/// </summary>
public static class MessageBusHostBuilderExtensions
{
    /// <summary>
    /// Registers an event handler with the message bus and adds it to the service collection.
    /// </summary>
    /// <typeparam name="THandler">The event handler type.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <returns>The builder for method chaining.</returns>
    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public static IMessageBusHostBuilder AddEventHandler<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IMessageBusHostBuilder builder)
        where THandler : class, IEventHandler
    {
        builder.Services.TryAddScoped<THandler>();
        builder.ConfigureMessageBus(static h => h.AddHandler<THandler>());

        return builder;
    }

    /// <summary>
    /// Registers an event handler with the message bus and adds it to the service collection,
    /// with additional consumer configuration.
    /// </summary>
    /// <typeparam name="THandler">The event handler type.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure the consumer descriptor.</param>
    /// <returns>The builder for method chaining.</returns>
    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public static IMessageBusHostBuilder AddEventHandler<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IMessageBusHostBuilder builder,
        Action<IConsumerDescriptor> configure)
        where THandler : class, IEventHandler
    {
        builder.Services.TryAddScoped<THandler>();
        builder.ConfigureMessageBus(h => h.AddHandler<THandler>(configure));

        return builder;
    }

    /// <summary>
    /// Registers a consumer with the message bus using a factory. The factory is invoked on each
    /// message bus build so every build receives a fresh consumer instance.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="consumerFactory">The factory that creates the consumer to register.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder AddConsumer(this IMessageBusHostBuilder builder, Func<Consumer> consumerFactory)
    {
        ArgumentNullException.ThrowIfNull(consumerFactory);

        builder.ConfigureMessageBus(h => h.AddConsumer(consumerFactory()));

        return builder;
    }

    /// <summary>Registers and configures a fresh consumer on each runtime build.</summary>
    public static IMessageBusHostBuilder AddConsumer(
        this IMessageBusHostBuilder builder,
        Func<Consumer> consumerFactory,
        Action<IConsumerDescriptor> configure)
    {
        ArgumentNullException.ThrowIfNull(consumerFactory);
        ArgumentNullException.ThrowIfNull(configure);
        builder.Configure<MessageBusSetup>(setup => setup.ConfigureMessageBus.Add(bus =>
        {
            var consumer = consumerFactory();
            bus.AddConsumer(consumer);
            bus.ConfigureDescriptorContext(context =>
                context.Configurations.Add(consumer.Identity, configure));
        }));
        return builder;
    }

    /// <summary>
    /// Registers a JSON type info resolver for AOT-compatible serialization.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="resolver">The JSON type info resolver to register.</param>
    /// <returns>The builder for method chaining.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IMessageBusHostBuilder AddJsonTypeInfoResolver(
        this IMessageBusHostBuilder builder,
        IJsonTypeInfoResolver resolver)
    {
        builder.ConfigureMessageBus(h => h.ConfigureServices(services => services.AddSingleton(resolver)));
        return builder;
    }

    /// <summary>
    /// Registers a batch event handler with the message bus and adds it to the service collection.
    /// </summary>
    /// <typeparam name="THandler">The batch event handler type.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">Optional action to configure batch options.</param>
    /// <returns>The builder for method chaining.</returns>
    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public static IMessageBusHostBuilder AddBatchHandler<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IMessageBusHostBuilder builder,
        Action<BatchOptions>? configure = null)
        where THandler : class, IBatchEventHandler
    {
        builder.Services.TryAddScoped<THandler>();
        builder.ConfigureMessageBus(h => h.AddBatchHandler<THandler>(configure));

        return builder;
    }

    /// <summary>
    /// Registers a saga with the message bus.
    /// </summary>
    /// <typeparam name="TSaga">The saga type.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder AddSaga<TSaga>(
        this IMessageBusHostBuilder builder)
        where TSaga : Saga, new()
    {
        builder.ConfigureMessageBus(static h => h.AddSaga<TSaga>());
        return builder;
    }

    /// <summary>
    /// Registers a saga factory that supplies a fresh instance for each runtime build.
    /// Two registrations producing the same concrete saga type fail during runtime creation.
    /// </summary>
    public static IMessageBusHostBuilder AddSaga<TSaga>(
        this IMessageBusHostBuilder builder,
        Func<TSaga> createSaga)
        where TSaga : Saga
    {
        ArgumentNullException.ThrowIfNull(createSaga);
        builder.Configure<MessageBusSetup>(options =>
            options.ConfigureMessageBus.Add(b => b.AddSaga(createSaga)));
        return builder;
    }

    /// <summary>
    /// Registers a request handler with the message bus and adds it to the service collection.
    /// </summary>
    /// <typeparam name="THandler">The request handler type.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <returns>The builder for method chaining.</returns>
    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public static IMessageBusHostBuilder AddRequestHandler<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IMessageBusHostBuilder builder)
        where THandler : class, IEventRequestHandler
    {
        builder.Services.TryAddScoped<THandler>();
        builder.ConfigureMessageBus(static h => h.AddHandler<THandler>());

        return builder;
    }

    /// <summary>
    /// Registers a request handler with the message bus and adds it to the service collection,
    /// with additional consumer configuration.
    /// </summary>
    /// <typeparam name="THandler">The request handler type.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure the consumer descriptor.</param>
    /// <returns>The builder for method chaining.</returns>
    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public static IMessageBusHostBuilder AddRequestHandler<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IMessageBusHostBuilder builder,
        Action<IConsumerDescriptor> configure)
        where THandler : class, IEventRequestHandler
    {
        builder.Services.TryAddScoped<THandler>();
        builder.ConfigureMessageBus(h => h.AddHandler<THandler>(configure));

        return builder;
    }

    /// <summary>
    /// Registers a consumer with the message bus and adds it to the service collection.
    /// </summary>
    /// <typeparam name="TConsumer">The consumer type implementing <see cref="IConsumer"/>.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <returns>The builder for method chaining.</returns>
    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public static IMessageBusHostBuilder AddConsumer<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TConsumer>(
        this IMessageBusHostBuilder builder)
        where TConsumer : class, IConsumer
    {
        builder.Services.TryAddScoped<TConsumer>();
        builder.ConfigureMessageBus(static h => h.AddHandler<TConsumer>());

        return builder;
    }

    /// <summary>
    /// Registers a consumer with the message bus and adds it to the service collection,
    /// with additional consumer configuration.
    /// </summary>
    /// <typeparam name="TConsumer">The consumer type implementing <see cref="IConsumer"/>.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure the consumer descriptor.</param>
    /// <returns>The builder for method chaining.</returns>
    [RequiresDynamicCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    [RequiresUnreferencedCode("Use source-generated AddConsumer(ConsumerFactory...) for AOT compatibility.")]
    public static IMessageBusHostBuilder AddConsumer<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TConsumer>(
        this IMessageBusHostBuilder builder,
        Action<IConsumerDescriptor> configure)
        where TConsumer : class, IConsumer
    {
        builder.Services.TryAddScoped<TConsumer>();
        builder.ConfigureMessageBus(h => h.AddHandler<TConsumer>(configure));

        return builder;
    }

    /// <summary>
    /// Registers additional services into the internal service collection used by the message bus.
    /// This is the message bus equivalent of Hot Chocolate's <c>ConfigureSchemaServices</c>.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure services.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder ConfigureBusServices(
        this IMessageBusHostBuilder builder,
        Action<IServiceCollection> configure)
    {
        builder.ConfigureMessageBus(h => h.ConfigureServices(configure));
        return builder;
    }

    /// <summary>
    /// Registers additional services into the internal service collection used by the message bus,
    /// with access to the application-level service provider for conditional registration.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure services with access to the service provider.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder ConfigureBusServices(
        this IMessageBusHostBuilder builder,
        Action<IServiceProvider, IServiceCollection> configure)
    {
        builder.ConfigureMessageBus(h => h.ConfigureServices(configure));
        return builder;
    }

    /// <summary>
    /// Registers a message type through the host builder.
    /// </summary>
    /// <typeparam name="TMessage">The message type to register.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder AddMessage<TMessage>(this IMessageBusHostBuilder builder)
        where TMessage : notnull
    {
        builder.ConfigureMessageBus(static h => h.AddMessage<TMessage>());
        return builder;
    }

    /// <summary>
    /// Registers a message type with custom configuration through the host builder.
    /// </summary>
    /// <typeparam name="TMessage">The message type to register.</typeparam>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure the message type descriptor.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder AddMessage<TMessage>(
        this IMessageBusHostBuilder builder,
        Action<IMessageTypeDescriptor> configure)
        where TMessage : notnull
    {
        builder.ConfigureMessageBus(h => h.AddMessage<TMessage>(configure));
        return builder;
    }

    /// <summary>
    /// Registers a convention through the host builder.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="convention">The convention to add.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder AddConvention(
        this IMessageBusHostBuilder builder,
        IConvention convention)
    {
        ArgumentNullException.ThrowIfNull(convention);

        builder.ConfigureMessageBus(h => h.AddConvention(convention));
        return builder;
    }

    /// <summary>
    /// Configures host information through the host builder.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure host information.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder Host(
        this IMessageBusHostBuilder builder,
        Action<IHostInfoDescriptor> configure)
    {
        builder.ConfigureMessageBus(h => h.Host(configure));
        return builder;
    }

    /// <summary>
    /// Configures host information with services from the application when the runtime is built.
    /// </summary>
    public static IMessageBusHostBuilder Host(
        this IMessageBusHostBuilder builder,
        Action<IServiceProvider, IHostInfoDescriptor> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        builder.Services.AddOptions<MessageBusSetup>(builder.Name)
            .Configure<IServiceProvider>((setup, services) =>
                setup.ConfigureMessageBus.Add(bus => bus.Host(host => configure(services, host))));
        return builder;
    }

    /// <summary>
    /// Modifies messaging options through the host builder.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to modify messaging options.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder ModifyOptions(
        this IMessageBusHostBuilder builder,
        Action<MessagingOptions> configure)
    {
        builder.ConfigureMessageBus(h => h.ModifyOptions(configure));
        return builder;
    }

    /// <summary>
    /// Sets the runtime mode of every transport that sets none in its own options.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="mode">The runtime mode of the transports.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder RuntimeMode(
        this IMessageBusHostBuilder builder,
        MessagingRuntimeMode mode)
    {
        builder.ConfigureMessageBus(h => h.ModifyOptions(o => o.RuntimeMode = mode));
        return builder;
    }

    /// <summary>
    /// Adds a dispatch middleware to the bus through the host builder.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configuration">The dispatch middleware configuration to add.</param>
    /// <param name="before">
    /// The key of the middleware to insert before, or <c>null</c> to not place it before another middleware.
    /// </param>
    /// <param name="after">
    /// The key of the middleware to insert after, or <c>null</c> to not place it after another middleware.
    /// </param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder UseDispatch(
        this IMessageBusHostBuilder builder,
        DispatchMiddlewareConfiguration configuration,
        string? before = null,
        string? after = null)
    {
        builder.ConfigureMessageBus(h => h.UseDispatch(configuration, before, after));
        return builder;
    }

    /// <summary>
    /// Adds a receive middleware to the bus through the host builder.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configuration">The receive middleware configuration to add.</param>
    /// <param name="before">
    /// The key of the middleware to insert before, or <c>null</c> to not place it before another middleware.
    /// </param>
    /// <param name="after">
    /// The key of the middleware to insert after, or <c>null</c> to not place it after another middleware.
    /// </param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder UseReceive(
        this IMessageBusHostBuilder builder,
        ReceiveMiddlewareConfiguration configuration,
        string? before = null,
        string? after = null)
    {
        builder.ConfigureMessageBus(h => h.UseReceive(configuration, before, after));
        return builder;
    }

    /// <summary>
    /// Adds a consumer middleware to the bus through the host builder.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configuration">The consumer middleware configuration to add.</param>
    /// <param name="before">
    /// The key of the middleware to insert before, or <c>null</c> to not place it before another middleware.
    /// </param>
    /// <param name="after">
    /// The key of the middleware to insert after, or <c>null</c> to not place it after another middleware.
    /// </param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder UseConsume(
        this IMessageBusHostBuilder builder,
        ConsumerMiddlewareConfiguration configuration,
        string? before = null,
        string? after = null)
    {
        builder.ConfigureMessageBus(h => h.UseConsume(configuration, before, after));
        return builder;
    }

    /// <summary>
    /// Applies a configuration action directly to the underlying message bus builder.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure the message bus builder.</param>
    public static void ConfigureMessageBus(this IMessageBusHostBuilder builder, Action<IMessageBusBuilder> configure)
    {
        builder.Configure<MessageBusSetup>(options => options.ConfigureMessageBus.Add(b => configure(b)));
    }

    /// <summary>
    /// Applies a configuration action to the descriptor context used during message bus setup.
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="configure">The action to configure the descriptor context.</param>
    public static void ConfigureDescriptorContext(
        this IMessageBusHostBuilder builder,
        Action<IMessagingConfigurationContext> configure)
    {
        builder.Configure<MessageBusSetup>(options =>
            options.ConfigureMessageBus.Add(b => b.ConfigureDescriptorContext(configure)));
    }

    private static void Configure<TOptions>(this IMessageBusHostBuilder builder, Action<TOptions> configure)
        where TOptions : class
    {
        builder.Services.Configure(builder.Name, configure);
    }
}
