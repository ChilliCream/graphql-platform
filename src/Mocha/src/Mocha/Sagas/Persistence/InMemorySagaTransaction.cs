namespace Mocha.Sagas;

/// <summary>
/// An in-memory transaction that stages changes and applies them on commit.
/// </summary>
internal sealed class InMemorySagaTransaction : ISagaTransaction
{
    private readonly InMemorySagaStateStorage _storage;
    private readonly Dictionary<(string SagaName, Guid Id), InMemorySagaState?> _versions;
    private readonly Dictionary<(string SagaName, Guid Id), InMemorySagaState?> _stagedChanges = [];
    private bool _isActive = true;

    /// <summary>
    /// Creates a transaction whose commit fails when an entry in <paramref name="versions"/> was
    /// replaced or removed since it was observed.
    /// </summary>
    /// <param name="storage">The storage the changes are applied to.</param>
    /// <param name="versions">The entries last observed by the owning store, by key.</param>
    public InMemorySagaTransaction(
        InMemorySagaStateStorage storage,
        Dictionary<(string SagaName, Guid Id), InMemorySagaState?> versions)
    {
        _storage = storage;
        _versions = versions;
    }

    public bool IsActive => _isActive;

    public void StageSave(string sagaName, Guid id, SagaStateBase state)
        => StageSave(sagaName, id, new InMemorySagaState(state));

    public void StageSave(string sagaName, Guid id, InMemorySagaState state)
    {
        if (!_isActive)
        {
            throw new InvalidOperationException("Transaction is no longer active.");
        }

        _stagedChanges[(sagaName, id)] = state;
    }

    public void StageDelete(string sagaName, Guid id)
    {
        if (!_isActive)
        {
            throw new InvalidOperationException("Transaction is no longer active.");
        }

        _stagedChanges[(sagaName, id)] = null;
    }

    public bool TryGetStagedState<T>(string sagaName, Guid id, out T? state)
    {
        if (_stagedChanges.TryGetValue((sagaName, id), out var staged))
        {
            state = staged is null ? default : staged.Read<T>();
            return true;
        }

        state = default;
        return false;
    }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        if (!_isActive)
        {
            return Task.CompletedTask;
        }

        _isActive = false;

        try
        {
            _storage.Apply(_stagedChanges, _versions);
        }
        finally
        {
            _stagedChanges.Clear();
        }

        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        if (!_isActive)
        {
            return Task.CompletedTask;
        }

        _isActive = false;
        _stagedChanges.Clear();

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (_isActive)
        {
            _isActive = false;
            _stagedChanges.Clear();
        }

        return ValueTask.CompletedTask;
    }
}
