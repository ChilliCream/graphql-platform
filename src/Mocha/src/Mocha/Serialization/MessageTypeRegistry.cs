using System.Collections.Immutable;

namespace Mocha;

/// <summary>
/// Thread-safe implementation of <see cref="IMessageTypeRegistry"/> that stores and resolves message type metadata by CLR type and identity string.
/// </summary>
/// <param name="serializerRegistry">The serializer registry used to resolve serializers for message types.</param>
/// <param name="options">The messaging options controlling strict registration mode.</param>
public sealed class MessageTypeRegistry(
    IMessageSerializerRegistry serializerRegistry,
    IReadOnlyMessagingOptions options) : IMessageTypeRegistry
{
    public IMessageSerializerRegistry Serializers => serializerRegistry;

    private readonly Lock _lock = new();
    private readonly HashSet<MessageType> _messageTypes = [];
    private readonly Dictionary<Type, MessageType> _messageTypesByType = [];
    private readonly Dictionary<string, MessageType> _messageTypesByIdentity = [];

    public IReadOnlySet<MessageType> MessageTypes => _messageTypes;

    public MessageType? GetMessageType(Type type)
    {
        return _messageTypesByType.GetValueOrDefault(type);
    }

    public MessageType? GetMessageType(string identity)
    {
        return _messageTypesByIdentity.GetValueOrDefault(identity);
    }

    public bool IsRegistered(Type type)
    {
        return _messageTypesByType.ContainsKey(type);
    }

    public void AddMessageType(MessageType messageType)
    {
        lock (_lock)
        {
            if (_messageTypesByIdentity.TryGetValue(messageType.Identity, out var existing)
                && existing.RuntimeType != messageType.RuntimeType)
            {
                throw ThrowHelper.DuplicateMessageIdentity(
                    messageType.Identity,
                    messageType.RuntimeType,
                    existing.RuntimeType);
            }

            if (_messageTypes.Add(messageType))
            {
                _messageTypesByType.Add(messageType.RuntimeType, messageType);
                _messageTypesByIdentity.Add(messageType.Identity, messageType);
            }
        }
    }

    public MessageType GetOrAdd(IMessagingConfigurationContext context, Type type)
    {
        var messageType = GetMessageType(type);
        if (messageType is not null)
        {
            return messageType;
        }

        // Mocha provides the tombstone types. Only the type that is deleted has to be registered.
        if (options.IsAotCompatible && !MessageType.IsTombstone(type))
        {
            throw ThrowHelper.MessageTypeNotRegistered(type);
        }

        lock (_lock)
        {
            messageType = GetMessageType(type);
            if (messageType is not null)
            {
                return messageType;
            }

            messageType = new MessageType(type);
            messageType.Initialize(context);
            AddMessageType(messageType);
            messageType.Complete(context);

            return messageType;
        }
    }
}
