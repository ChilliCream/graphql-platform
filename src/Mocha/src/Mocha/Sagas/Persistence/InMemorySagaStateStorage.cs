using System.Collections.Concurrent;

namespace Mocha.Sagas;

/// <summary>
/// Singleton storage for in-memory saga states.
/// </summary>
public sealed class InMemorySagaStateStorage
{
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<(string SagaName, Guid Id), InMemorySagaState> _states = new();

    /// <summary>
    /// Saves a saga state to in-memory storage, creating or overwriting an existing entry.
    /// </summary>
    /// <param name="sagaName">The name of the saga.</param>
    /// <param name="id">The unique identifier of the saga instance.</param>
    /// <param name="state">The saga state to save.</param>
    public void Save(string sagaName, Guid id, SagaStateBase state)
    {
        var entry = new InMemorySagaState(state);

        lock (_sync)
        {
            _states[(sagaName, id)] = entry;
        }
    }

    /// <summary>
    /// Deletes a saga state from in-memory storage.
    /// </summary>
    /// <param name="sagaName">The name of the saga.</param>
    /// <param name="id">The unique identifier of the saga instance to delete.</param>
    public void Delete(string sagaName, Guid id)
    {
        lock (_sync)
        {
            _states.TryRemove((sagaName, id), out _);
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
        return _states.TryGetValue((sagaName, id), out var state) ? state.Read<T>() : default;
    }

    internal InMemorySagaState? Get(string sagaName, Guid id)
    {
        return _states.TryGetValue((sagaName, id), out var state) ? state : null;
    }

    /// <summary>
    /// Applies all changes, or none of them when an entry listed in <paramref name="versions"/>
    /// is no longer the stored one. A <c>null</c> change or version stands for an absent entry.
    /// </summary>
    /// <param name="changes">The entries to store, by key.</param>
    /// <param name="versions">
    /// The entries last observed by the caller, by key. Updated with the applied entries.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// An observed entry was replaced or removed since it was observed.
    /// </exception>
    internal void Apply(
        IReadOnlyCollection<KeyValuePair<(string SagaName, Guid Id), InMemorySagaState?>> changes,
        Dictionary<(string SagaName, Guid Id), InMemorySagaState?> versions)
    {
        lock (_sync)
        {
            foreach (var (key, _) in changes)
            {
                if (versions.TryGetValue(key, out var version)
                    && !ReferenceEquals(Get(key.SagaName, key.Id), version))
                {
                    throw ThrowHelper.SagaStateModifiedConcurrently(key.SagaName, key.Id);
                }
            }

            foreach (var (key, state) in changes)
            {
                if (state is null)
                {
                    _states.TryRemove(key, out _);
                }
                else
                {
                    _states[key] = state;
                }

                versions[key] = state;
            }
        }
    }

    /// <summary>
    /// Gets the number of saga states currently stored.
    /// </summary>
    public int Count => _states.Count;

    /// <summary>
    /// Clears all stored saga states.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _states.Clear();
        }
    }
}
