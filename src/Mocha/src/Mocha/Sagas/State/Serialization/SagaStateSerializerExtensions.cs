namespace Mocha.Sagas;

internal static class SagaStateSerializerExtensions
{
    /// <summary>
    /// Reads a stored saga state as <typeparamref name="T"/>, or returns <c>default</c> when the
    /// stored state of <paramref name="stateType"/> cannot be a <typeparamref name="T"/>.
    /// </summary>
    /// <param name="serializer">The serializer of the saga.</param>
    /// <param name="body">The serialized state.</param>
    /// <param name="stateType">The state type of the saga.</param>
    public static T? DeserializeState<T>(
        this ISagaStateSerializer serializer,
        ReadOnlyMemory<byte> body,
        Type stateType)
    {
        var state = serializer.Deserialize(body);

        if (state is T typed)
        {
            return typed;
        }

        if (stateType.IsInstanceOfType(state) || !typeof(T).IsAssignableFrom(stateType))
        {
            return default;
        }

        return serializer.Deserialize<T>(body);
    }
}
