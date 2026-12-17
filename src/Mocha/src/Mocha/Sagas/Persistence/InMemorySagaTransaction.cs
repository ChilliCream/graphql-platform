namespace Mocha.Sagas;

/// <summary>
/// An in-memory transaction that stages changes and applies them on commit.
/// </summary>
internal sealed class InMemorySagaTransaction : ISagaTransaction
{
    private readonly InMemorySagaStateStorage _storage;
    private readonly Dictionary<(string SagaName, Guid Id), InMemorySagaState?> _stagedChanges = [];
    private bool _isActive = true;

    public InMemorySagaTransaction(InMemorySagaStateStorage storage)
    {
        _storage = storage;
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
            state = staged.HasValue ? staged.Value.Read<T>() : default;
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

        foreach (var ((sagaName, id), state) in _stagedChanges)
        {
            if (state is null)
            {
                _storage.Delete(sagaName, id);
            }
            else
            {
                _storage.Save(sagaName, id, state.Value);
            }
        }

        _stagedChanges.Clear();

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
