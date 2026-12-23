namespace Mocha.Sagas;

/// <summary>
/// A scoped in-memory implementation of <see cref="ISagaStore"/> for development, testing,
/// and scenarios where saga state persistence is not required across process restarts.
/// Applying a save or delete, directly or on commit, fails with an
/// <see cref="InvalidOperationException"/> when another store changed the state after this store
/// last loaded, saved or deleted it.
/// </summary>
public sealed class InMemorySagaStore : ISagaStore
{
    private readonly InMemorySagaStateStorage _storage;
    private readonly Dictionary<(string SagaName, Guid Id), InMemorySagaState?> _versions = [];
    private InMemorySagaTransaction? _transaction;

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

        _transaction = new InMemorySagaTransaction(_storage, _versions);

        return Task.FromResult<ISagaTransaction>(_transaction);
    }

    /// <inheritdoc />
    public Task SaveAsync<T>(Saga saga, T state, CancellationToken cancellationToken)
        where T : SagaStateBase
    {
        var snapshot = new InMemorySagaState(saga, state);

        if (_transaction is { IsActive: true })
        {
            _transaction.StageSave(saga.Name, state.Id, snapshot);
        }
        else
        {
            _storage.Apply([new((saga.Name, state.Id), snapshot)], _versions);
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
            _storage.Apply([new((saga.Name, id), null)], _versions);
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

        var state = _storage.Get(saga.Name, id);
        _versions[(saga.Name, id)] = state;

        return Task.FromResult(state is null ? default : state.Read<T>(saga));
    }
}
