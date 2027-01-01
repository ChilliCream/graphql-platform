namespace Mocha.Sagas;

/// <summary>
/// A scoped in-memory implementation of <see cref="ISagaStore"/> for development, testing,
/// and scenarios where saga state persistence is not required across process restarts.
/// </summary>
/// <remarks>
/// A change of a state that was changed, deleted or inserted since this store loaded it fails with
/// a <see cref="SagaConcurrencyException"/>. A delete of a state that was not loaded is not checked.
/// </remarks>
public sealed class InMemorySagaStore : ISagaStore
{
    private readonly InMemorySagaStateStorage _storage;
    private InMemorySagaTransaction? _transaction;

    // The versions seen outside a transaction. A transaction tracks its own.
    private readonly Dictionary<(string SagaName, Guid Id), long> _versions = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemorySagaStore"/> class.
    /// </summary>
    /// <param name="storage">The shared in-memory state storage.</param>
    public InMemorySagaStore(InMemorySagaStateStorage storage)
    {
        _storage = storage;
    }

    /// <inheritdoc />
    public Task<ISagaTransaction> StartTransactionAsync(CancellationToken cancellationToken)
    {
        if (_transaction is { IsActive: true })
        {
            return Task.FromResult<ISagaTransaction>(NoOpSagaTransaction.Instance);
        }

        // The transaction can change the states seen before it, so their versions are outdated.
        _versions.Clear();
        _transaction = new InMemorySagaTransaction(_storage);

        return Task.FromResult<ISagaTransaction>(_transaction);
    }

    /// <inheritdoc />
    public Task SaveAsync<T>(Saga saga, T state, CancellationToken cancellationToken) where T : SagaStateBase
    {
        if (_transaction is { IsActive: true })
        {
            _transaction.StageSave(saga.Name, state.Id, new InMemorySagaState(saga, state));
        }
        else
        {
            var key = (saga.Name, state.Id);
            var change = new InMemorySagaChange(
                new InMemorySagaState(saga, state),
                _versions.GetValueOrDefault(key, InMemorySagaStateStorage.NotStored));
            _versions[key] = _storage.Apply(key, change);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteAsync(Saga saga, Guid id, CancellationToken cancellationToken)
    {
        if (_transaction is { IsActive: true })
        {
            _transaction.StageDelete(saga.Name, id);
        }
        else
        {
            var key = (saga.Name, id);
            long? expectedVersion = _versions.TryGetValue(key, out var version) ? version : null;
            _storage.Apply(key, new InMemorySagaChange(State: null, expectedVersion));
            _versions.Remove(key);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<T?> LoadAsync<T>(Saga saga, Guid id, CancellationToken cancellationToken)
    {
        if (_transaction is { IsActive: true }
            && _transaction.TryGetStagedState<T>(saga.Name, id, out var staged))
        {
            return Task.FromResult(staged);
        }

        var state = _storage.Load<T>(saga, id, out var version);

        if (state is not null)
        {
            if (_transaction is { IsActive: true })
            {
                _transaction.TrackLoaded(saga.Name, id, version);
            }
            else
            {
                _versions[(saga.Name, id)] = version;
            }
        }

        return Task.FromResult<T?>(state);
    }
}
