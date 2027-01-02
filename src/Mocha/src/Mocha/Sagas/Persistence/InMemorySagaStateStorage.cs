namespace Mocha.Sagas;

/// <summary>
/// Singleton storage for in-memory saga states.
/// </summary>
public sealed class InMemorySagaStateStorage
{
    /// <summary>
    /// The version of a state that is not stored.
    /// </summary>
    internal const long NotStored = 0;

    private readonly Lock _lock = new();
    private readonly Dictionary<(string SagaName, Guid Id), Entry> _states = [];
    private long _lastVersion;

    /// <summary>
    /// Saves a saga state to in-memory storage, creating or overwriting an existing entry.
    /// </summary>
    /// <param name="sagaName">The name of the saga.</param>
    /// <param name="id">The unique identifier of the saga instance.</param>
    /// <param name="state">The saga state to save.</param>
    public void Save(string sagaName, Guid id, SagaStateBase state)
    {
        lock (_lock)
        {
            Write((sagaName, id), new InMemorySagaState(state));
        }
    }

    /// <summary>
    /// Deletes a saga state from in-memory storage.
    /// </summary>
    /// <param name="sagaName">The name of the saga.</param>
    /// <param name="id">The unique identifier of the saga instance to delete.</param>
    public void Delete(string sagaName, Guid id)
    {
        lock (_lock)
        {
            _states.Remove((sagaName, id));
        }
    }

    /// <summary>
    /// Loads a saga state from in-memory storage.
    /// </summary>
    /// <typeparam name="T">The type to cast the state to.</typeparam>
    /// <param name="sagaName">The name of the saga.</param>
    /// <param name="id">The unique identifier of the saga instance to load.</param>
    /// <returns>The saga state cast to <typeparamref name="T"/>, or <c>default</c> if not found or not of the expected type.</returns>
    public T? Load<T>(string sagaName, Guid id)
    {
        return TryGet((sagaName, id), out var entry) ? entry.State.Read<T>() : default;
    }

    internal T? Load<T>(Saga saga, Guid id, out long version)
    {
        var found = TryGet((saga.Name, id), out var entry);
        version = entry.Version;

        return found ? entry.State.Read<T>(saga) : default;
    }

    /// <summary>
    /// Applies all changes, or none when one of their states does not have the expected version.
    /// </summary>
    internal void Apply(IReadOnlyDictionary<(string SagaName, Guid Id), InMemorySagaChange> changes)
    {
        lock (_lock)
        {
            foreach (var (key, change) in changes)
            {
                EnsureExpectedVersion(key, change);
            }

            foreach (var (key, change) in changes)
            {
                Write(key, change.State);
            }
        }
    }

    /// <summary>
    /// Applies one change and returns the version the state has afterwards.
    /// </summary>
    internal long Apply((string SagaName, Guid Id) key, InMemorySagaChange change)
    {
        lock (_lock)
        {
            EnsureExpectedVersion(key, change);

            return Write(key, change.State);
        }
    }

    /// <summary>
    /// Gets the number of saga states currently stored.
    /// </summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _states.Count;
            }
        }
    }

    /// <summary>
    /// Clears all stored saga states.
    /// </summary>
    public void Clear()
    {
        lock (_lock)
        {
            _states.Clear();
        }
    }

    private bool TryGet((string SagaName, Guid Id) key, out Entry entry)
    {
        lock (_lock)
        {
            return _states.TryGetValue(key, out entry);
        }
    }

    private void EnsureExpectedVersion((string SagaName, Guid Id) key, InMemorySagaChange change)
    {
        if (change.ExpectedVersion is { } expected
            && _states.GetValueOrDefault(key).Version != expected)
        {
            throw ThrowHelper.SagaStateConcurrency(key.SagaName, key.Id);
        }
    }

    private long Write((string SagaName, Guid Id) key, InMemorySagaState? state)
    {
        if (state is not { } value)
        {
            _states.Remove(key);
            return NotStored;
        }

        _states[key] = new Entry(value, ++_lastVersion);
        return _lastVersion;
    }

    private readonly record struct Entry(InMemorySagaState State, long Version);
}
