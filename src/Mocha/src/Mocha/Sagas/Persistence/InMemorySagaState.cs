using System.Text.Json;
using Mocha.Utils;

namespace Mocha.Sagas;

/// <summary>
/// A serialized store entry or a state supplied directly through the low-level storage API.
/// Each instance is a distinct version of a stored saga state.
/// </summary>
internal sealed class InMemorySagaState
{
    private readonly SagaStateBase? _seed;
    private readonly ISagaStateSerializer? _serializer;
    private readonly Type? _stateType;
    private readonly byte[]? _body;

    public InMemorySagaState(SagaStateBase seed) => _seed = seed;

    public InMemorySagaState(Saga saga, SagaStateBase state)
    {
        _serializer = GetSerializer(saga);
        _stateType = saga.StateType;
        using var writer = new PooledArrayWriter();
        _serializer.Serialize((object)state, writer);
        _body = writer.WrittenMemory.ToArray();
    }

    public T? Read<T>(Saga? saga = null)
    {
        if (_serializer is not null)
        {
            return _serializer.DeserializeState<T>(_body, _stateType!);
        }

        if (_seed is not T typed)
        {
            return default;
        }

        return saga is not null && _seed.GetType() == saga.StateType
            ? new InMemorySagaState(saga, _seed).Read<T>()
            : typed;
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
