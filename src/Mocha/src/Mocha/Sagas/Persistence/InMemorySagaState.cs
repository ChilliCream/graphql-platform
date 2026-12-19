using System.Text.Json;
using Mocha.Utils;

namespace Mocha.Sagas;

/// <summary>
/// A serialized store entry or a state supplied directly through the low-level storage API.
/// </summary>
internal readonly struct InMemorySagaState
{
    private readonly SagaStateBase? _seed;
    private readonly ISagaStateSerializer? _serializer;
    private readonly byte[]? _body;

    public InMemorySagaState(SagaStateBase seed) => _seed = seed;

    public InMemorySagaState(Saga saga, SagaStateBase state)
    {
        _serializer = GetSerializer(saga);
        using var writer = new PooledArrayWriter();
        _serializer.Serialize((object)state, writer);
        _body = writer.WrittenMemory.ToArray();
    }

    public T? Read<T>(Saga? saga = null)
    {
        if (_serializer is not null)
        {
            return _serializer.Deserialize(_body) is T state ? state : default;
        }

        if (_seed is not T typed)
        {
            return default;
        }

        return saga is null ? typed : new InMemorySagaState(saga, _seed).Read<T>();
    }

    private static ISagaStateSerializer GetSerializer(Saga saga)
    {
        if (saga.StateSerializer is { } serializer)
        {
            return serializer;
        }

        // Standalone stores can be used without initializing a messaging runtime.
        if (JsonSerializer.IsReflectionEnabledByDefault)
        {
            return new JsonSagaStateSerializerFactory([], new MessagingOptions()).GetSerializer(saga.StateType);
        }

        throw ThrowHelper.SagaNotInitialized();
    }
}
