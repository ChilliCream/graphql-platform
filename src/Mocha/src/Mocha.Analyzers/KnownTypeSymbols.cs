using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Mocha.Analyzers;

/// <summary>
/// Represents a cache of commonly used Mocha mediator type symbols resolved from a
/// <see cref="Compilation"/>. Symbols are resolved lazily on first access.
/// A single instance is shared across all syntax nodes for a given compilation via
/// <see cref="GetOrCreate"/>.
/// </summary>
public sealed class KnownTypeSymbols
{
    private static readonly ConditionalWeakTable<Compilation, KnownTypeSymbols> s_cache = new();

    private readonly Compilation _compilation;

    private Resolved<INamedTypeSymbol?>? _commandHandlerVoid;
    private Resolved<INamedTypeSymbol?>? _commandHandlerResponse;
    private Resolved<INamedTypeSymbol?>? _queryHandler;
    private Resolved<INamedTypeSymbol?>? _notificationHandler;
    private Resolved<INamedTypeSymbol?>? _commandVoid;
    private Resolved<INamedTypeSymbol?>? _commandOfT;
    private Resolved<INamedTypeSymbol?>? _queryOfT;
    private Resolved<INamedTypeSymbol?>? _eventHandler;
    private Resolved<INamedTypeSymbol?>? _eventRequestHandlerVoid;
    private Resolved<INamedTypeSymbol?>? _eventRequestHandlerResponse;
    private Resolved<INamedTypeSymbol?>? _consumer;
    private Resolved<INamedTypeSymbol?>? _batchEventHandler;
    private Resolved<INamedTypeSymbol?>? _saga;
    private Resolved<INamedTypeSymbol?>? _eventRequest;
    private Resolved<INamedTypeSymbol?>? _eventRequestOfT;
    private Resolved<INamedTypeSymbol?>? _messageBus;
    private Resolved<INamedTypeSymbol?>? _dbContextOutbox;
    private Resolved<INamedTypeSymbol?>? _sender;
    private Resolved<INamedTypeSymbol?>? _publisher;
    private Resolved<INamedTypeSymbol?>? _messageBusHostBuilderExtensions;
    private Resolved<INamedTypeSymbol?>? _messageBusBuilder;
    private Resolved<INamedTypeSymbol?>? _foamStepAttribute;

    private KnownTypeSymbols(Compilation compilation)
    {
        _compilation = compilation;
    }

    /// <summary>
    /// Gets or creates a <see cref="KnownTypeSymbols"/> instance for the specified compilation.
    /// The instance is cached and reused for the lifetime of the <paramref name="compilation"/> object.
    /// </summary>
    public static KnownTypeSymbols GetOrCreate(Compilation compilation)
        => s_cache.GetValue(compilation, static c => new KnownTypeSymbols(c));

    /// <summary>
    /// Gets the symbol for the <c>ICommandHandler&lt;TCommand&gt;</c> interface (void return).
    /// </summary>
    public INamedTypeSymbol? ICommandHandlerVoid
        => Resolve(SyntaxConstants.ICommandHandlerVoid, ref _commandHandlerVoid);

    /// <summary>
    /// Gets the symbol for the <c>ICommandHandler&lt;TCommand, TResponse&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? ICommandHandlerResponse
        => Resolve(SyntaxConstants.ICommandHandlerResponse, ref _commandHandlerResponse);

    /// <summary>
    /// Gets the symbol for the <c>IQueryHandler&lt;TQuery, TResponse&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? IQueryHandler
        => Resolve(SyntaxConstants.IQueryHandler, ref _queryHandler);

    /// <summary>
    /// Gets the symbol for the <c>INotificationHandler&lt;TNotification&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? INotificationHandler
        => Resolve(SyntaxConstants.INotificationHandler, ref _notificationHandler);

    /// <summary>
    /// Gets the symbol for the <c>ICommand</c> marker interface (void return).
    /// </summary>
    public INamedTypeSymbol? ICommandVoid
        => Resolve(SyntaxConstants.ICommand, ref _commandVoid);

    /// <summary>
    /// Gets the symbol for the <c>ICommand&lt;TResponse&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? ICommandOfT
        => Resolve(SyntaxConstants.ICommandOfT, ref _commandOfT);

    /// <summary>
    /// Gets the symbol for the <c>IQuery&lt;TResponse&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? IQueryOfT
        => Resolve(SyntaxConstants.IQueryOfT, ref _queryOfT);

    /// <summary>
    /// Gets the symbol for the <c>IEventHandler&lt;TEvent&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? IEventHandler
        => Resolve(SyntaxConstants.IEventHandler, ref _eventHandler);

    /// <summary>
    /// Gets the symbol for the <c>IEventRequestHandler&lt;TRequest&gt;</c> interface (void return).
    /// </summary>
    public INamedTypeSymbol? IEventRequestHandlerVoid
        => Resolve(SyntaxConstants.IEventRequestHandlerVoid, ref _eventRequestHandlerVoid);

    /// <summary>
    /// Gets the symbol for the <c>IEventRequestHandler&lt;TRequest, TResponse&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? IEventRequestHandlerResponse
        => Resolve(SyntaxConstants.IEventRequestHandlerResponse, ref _eventRequestHandlerResponse);

    /// <summary>
    /// Gets the symbol for the <c>IConsumer&lt;TMessage&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? IConsumer
        => Resolve(SyntaxConstants.IConsumer, ref _consumer);

    /// <summary>
    /// Gets the symbol for the <c>IBatchEventHandler&lt;TEvent&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? IBatchEventHandler
        => Resolve(SyntaxConstants.IBatchEventHandler, ref _batchEventHandler);

    /// <summary>
    /// Gets the symbol for the <c>Saga&lt;TState&gt;</c> abstract class.
    /// </summary>
    public INamedTypeSymbol? Saga
        => Resolve(SyntaxConstants.Saga, ref _saga);

    /// <summary>
    /// Gets the symbol for the <c>IEventRequest</c> marker interface (void return).
    /// </summary>
    public INamedTypeSymbol? IEventRequest
        => Resolve(SyntaxConstants.IEventRequest, ref _eventRequest);

    /// <summary>
    /// Gets the symbol for the <c>IEventRequest&lt;TResponse&gt;</c> interface.
    /// </summary>
    public INamedTypeSymbol? IEventRequestOfT
        => Resolve(SyntaxConstants.IEventRequestOfT, ref _eventRequestOfT);

    /// <summary>
    /// Gets the symbol for the <c>IMessageBus</c> interface.
    /// </summary>
    public INamedTypeSymbol? IMessageBus
        => Resolve(SyntaxConstants.IMessageBus, ref _messageBus);

    /// <summary>
    /// Gets the symbol for the <c>DbContextOutbox</c> class.
    /// </summary>
    public INamedTypeSymbol? DbContextOutbox
        => Resolve(SyntaxConstants.DbContextOutbox, ref _dbContextOutbox);

    /// <summary>
    /// Gets the symbol for the <c>ISender</c> interface (Mediator).
    /// </summary>
    public INamedTypeSymbol? ISender
        => Resolve(SyntaxConstants.ISender, ref _sender);

    /// <summary>
    /// Gets the symbol for the <c>IPublisher</c> interface (Mediator).
    /// </summary>
    public INamedTypeSymbol? IPublisher
        => Resolve(SyntaxConstants.IPublisher, ref _publisher);

    /// <summary>
    /// Gets the symbol for the <c>MessageBusHostBuilderExtensions</c> class declaring
    /// the <c>AddMessage&lt;TMessage&gt;</c> host builder registration methods.
    /// </summary>
    public INamedTypeSymbol? MessageBusHostBuilderExtensions
        => Resolve(SyntaxConstants.MessageBusHostBuilderExtensions, ref _messageBusHostBuilderExtensions);

    /// <summary>
    /// Gets the symbol for the <c>IMessageBusBuilder</c> interface declaring
    /// the <c>AddMessage&lt;TMessage&gt;</c> registration methods.
    /// </summary>
    public INamedTypeSymbol? IMessageBusBuilder
        => Resolve(SyntaxConstants.IMessageBusBuilder, ref _messageBusBuilder);

    /// <summary>
    /// Gets the symbol for Foam's <c>StepAttribute</c> class.
    /// </summary>
    public INamedTypeSymbol? FoamStepAttribute
        => Resolve(SyntaxConstants.FoamStepAttribute, ref _foamStepAttribute);

    /// <summary>
    /// Determines whether the message type is a Foam step of this compilation. Foam generates the handler
    /// of such a step, and a source generator cannot see what another source generator produces.
    /// </summary>
    public bool HasFoamHandler(ITypeSymbol messageType)
        => FoamStepAttribute is { } stepAttribute
            && SymbolEqualityComparer.Default.Equals(messageType.ContainingAssembly, _compilation.Assembly)
            && messageType.GetAttributes().Any(
                a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, stepAttribute));

    private INamedTypeSymbol? Resolve(string metadataName, ref Resolved<INamedTypeSymbol?>? field)
    {
        var snapshot = Interlocked.CompareExchange(ref field, null, null);
        if (snapshot is not null)
        {
            return snapshot.Value;
        }

        var resolved = new Resolved<INamedTypeSymbol?>(_compilation.GetTypeByMetadataName(metadataName));
        var existing = Interlocked.CompareExchange(ref field, resolved, null);
        return (existing ?? resolved).Value;
    }

    private sealed class Resolved<T>(T value)
    {
        public readonly T Value = value;
    }
}
