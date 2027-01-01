namespace Mocha.Sagas;

/// <summary>
/// An in-memory transaction that stages changes and applies them on commit.
/// </summary>
internal sealed class InMemorySagaTransaction : ISagaTransaction
{
    private readonly InMemorySagaStateStorage _storage;
    private readonly Dictionary<(string SagaName, Guid Id), long> _loadedVersions = [];
    private readonly Dictionary<(string SagaName, Guid Id), InMemorySagaChange> _stagedChanges = [];
    private bool _isActive = true;

    public InMemorySagaTransaction(InMemorySagaStateStorage storage)
    {
        _storage = storage;
    }

    public bool IsActive => _isActive;

    public void TrackLoaded(string sagaName, Guid id, long version)
        => _loadedVersions[(sagaName, id)] = version;

    public void StageSave(string sagaName, Guid id, SagaStateBase state)
        => StageSave(sagaName, id, new InMemorySagaState(state));

    // A state that was not loaded is an insert.
    public void StageSave(string sagaName, Guid id, InMemorySagaState state)
        => Stage((sagaName, id), state, InMemorySagaStateStorage.NotStored);

    public void StageDelete(string sagaName, Guid id)
        => Stage((sagaName, id), state: null, unloadedVersion: null);

    public bool TryGetStagedState<T>(string sagaName, Guid id, out T? state)
    {
        if (_stagedChanges.TryGetValue((sagaName, id), out var staged))
        {
            state = staged.State is { } value ? value.Read<T>() : default;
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
        _storage.Apply(_stagedChanges);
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

    private void Stage(
        (string SagaName, Guid Id) key,
        InMemorySagaState? state,
        long? unloadedVersion)
    {
        if (!_isActive)
        {
            throw new InvalidOperationException("Transaction is no longer active.");
        }

        // The first change of a state decides which stored version the commit expects.
        var expectedVersion = _stagedChanges.TryGetValue(key, out var staged)
            ? staged.ExpectedVersion
            : _loadedVersions.TryGetValue(key, out var version)
                ? version
                : unloadedVersion;

        _stagedChanges[key] = new InMemorySagaChange(state, expectedVersion);
    }
}
