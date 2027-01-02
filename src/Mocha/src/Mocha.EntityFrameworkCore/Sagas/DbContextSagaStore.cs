using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Utils;

namespace Mocha.Sagas.EfCore;

/// <summary>
/// An EF Core-backed saga store scoped to a single <see cref="DbContext"/> lifetime,
/// implementing <see cref="ISagaStore"/> for saga state persistence.
/// </summary>
/// <remarks>
/// This store uses the provided <see cref="DbContext"/> for all database operations
/// including transaction management, state serialization via JSON documents, and
/// optimistic concurrency via version stamps. It is designed to be created per-scope
/// and disposed alongside the owning DbContext. Serialization is performed under a
/// lock to safely reuse pooled buffers.
/// </remarks>
/// <param name="context">The EF Core <see cref="DbContext"/> used for saga state persistence.</param>
/// <param name="timeProvider">The clock that gives the creation and update times of a saga state.</param>
internal sealed class DbContextSagaStore(DbContext context, TimeProvider timeProvider)
    : ISagaStore, IDisposable
{
    private readonly object _lock = new();
    private readonly List<JsonDocument> _documents = [];
    private PooledArrayWriter? _arrayWriter;
    private List<byte[]>? _buffers;

    /// <summary>
    /// Creates a new <see cref="DbContextSagaStore"/> by resolving the specified DbContext type from the service provider.
    /// </summary>
    /// <param name="contextType">The <see cref="Type"/> of the DbContext to resolve.</param>
    /// <param name="services">The service provider used to resolve the DbContext and the clock.</param>
    /// <returns>A new <see cref="DbContextSagaStore"/> backed by the resolved DbContext.</returns>
    public static DbContextSagaStore Create(Type contextType, IServiceProvider services)
    {
        var dbContext = (DbContext)services.GetRequiredService(contextType);
        return new DbContextSagaStore(dbContext, services.GetTimeProvider());
    }

    /// <summary>
    /// Starts a new saga transaction if no database transaction is already active on the DbContext;
    /// otherwise returns a no-op transaction to avoid nesting.
    /// </summary>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    /// <returns>
    /// An <see cref="EfCoreSagaTransaction"/> wrapping a new database transaction, or
    /// <see cref="NoOpSagaTransaction.Instance"/> when a transaction is already in progress.
    /// </returns>
    public async Task<ISagaTransaction> StartTransactionAsync(CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is not { })
        {
            var currentTransaction = await context.Database
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            return new EfCoreSagaTransaction(currentTransaction);
        }

        return NoOpSagaTransaction.Instance;
    }

    /// <summary>
    /// Persists the saga state, inserting a new record or updating the existing one via EF Core change tracking.
    /// </summary>
    /// <typeparam name="T">The saga state type derived from <see cref="SagaStateBase"/>.</typeparam>
    /// <param name="saga">The saga definition providing name and serialization metadata.</param>
    /// <param name="state">The saga state instance to persist.</param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    /// <exception cref="DbUpdateConcurrencyException">
    /// Thrown when the saga state was changed or deleted by another writer since it was loaded,
    /// when a state that was not loaded exists, or when its insert fails.
    /// </exception>
    public async Task SaveAsync<T>(Saga saga, T state, CancellationToken cancellationToken) where T : SagaStateBase
    {
        var set = context.Set<SagaState>();
        // A tracked state is one that this store loaded or saved.
        var isTracked = set.Local.Any(x => x.SagaName == saga.Name && x.Id == state.Id);
        var sagaState = await set
            .AsTracking()
            .Where(x => x.SagaName == saga.Name && x.Id == state.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        // A tracked state without a row was deleted by another writer since this store loaded it.
        if (sagaState is null && isTracked)
        {
            throw EntityFrameworkCore.ThrowHelper.SagaStateDeleted(saga.Name, state.Id);
        }

        if (sagaState is not null && !isTracked)
        {
            // Kept tracked, the next save of this store would take it for a loaded state.
            context.Entry(sagaState).State = EntityState.Detached;
            sagaState.State.Dispose();
            throw EntityFrameworkCore.ThrowHelper.SagaStateExists(saga.Name, state.Id);
        }

        var document = ToJsonDocument(saga, state);
        _documents.Add(document);

        var now = timeProvider.GetUtcNow();

        if (sagaState is null)
        {
            sagaState ??= new SagaState(
                state.Id,
                saga.Name,
                document,
                now,
                now);
            sagaState.Version = NewVersion();
            set.Add(sagaState);
        }
        else
        {
            // The tracked entity owns its document; the one being replaced is released here rather
            // than on load, so the entity never holds a disposed document while it is tracked.
            var previous = sagaState.State;
            sagaState.State = document;
            sagaState.UpdatedAt = now;
            sagaState.Version = NewVersion();
            set.Entry(sagaState).Property(x => x.State).IsModified = true;
            previous.Dispose();
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (IsFailedInsert(ex))
        {
            // Another writer can insert the state after the lookup. The providers report that in
            // their own ways, so every failed insert counts as a conflict.
            context.Entry(sagaState).State = EntityState.Detached;
            throw EntityFrameworkCore.ThrowHelper.SagaStateInsertFailed(saga.Name, state.Id, ex);
        }
    }

    /// <summary>
    /// Deletes the persisted saga state for the given saga and instance identifier, if it exists.
    /// </summary>
    /// <param name="saga">The saga definition identifying which saga type to delete.</param>
    /// <param name="id">The unique identifier of the saga instance to remove.</param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    /// <exception cref="DbUpdateConcurrencyException">
    /// Thrown when the saga state was changed or deleted by another writer since it was loaded.
    /// </exception>
    public async Task DeleteAsync(Saga saga, Guid id, CancellationToken cancellationToken)
    {
        var set = context.Set<SagaState>();

        var sagaState = await set
            .AsTracking()
            .FirstOrDefaultAsync(
                x => x.SagaName == saga.Name && x.Id == id,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (sagaState is not null)
        {
            set.Remove(sagaState);
        }
        else if (set.Local.Any(x => x.SagaName == saga.Name && x.Id == id))
        {
            // A tracked state without a row was deleted by another writer since it was loaded.
            throw EntityFrameworkCore.ThrowHelper.SagaStateDeleted(saga.Name, id);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads and deserializes the saga state for the given saga and instance identifier.
    /// </summary>
    /// <typeparam name="T">The target type to deserialize the saga state into.</typeparam>
    /// <param name="saga">The saga definition providing name and deserialization metadata.</param>
    /// <param name="id">The unique identifier of the saga instance to load.</param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    /// <returns>The deserialized saga state, or <c>default</c> if no state is found for the given identifier.</returns>
    public async Task<T?> LoadAsync<T>(Saga saga, Guid id, CancellationToken cancellationToken)
    {
        // The state is loaded tracked so the save that follows checks the version observed here.
        // Its document stays with the tracked entity and is released when a save replaces it or
        // when this store is disposed.
        var sageState = await context
            .Set<SagaState>()
            .AsTracking()
            .Where(x => x.SagaName == saga.Name && x.Id == id)
            .FirstOrDefaultAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (sageState?.State is not { } document)
        {
            return default;
        }

        _documents.Add(document);
        return FromJsonDocument<T>(saga, document);
    }

    /// <inheritdoc />
    public bool IsConflict(Exception exception) => exception is DbUpdateConcurrencyException;

    private static bool IsFailedInsert(DbUpdateException exception)
        => exception is not DbUpdateConcurrencyException
            && exception.Entries.Any(x => x is { Entity: SagaState, State: EntityState.Added });

    private JsonDocument ToJsonDocument(Saga saga, SagaStateBase state)
    {
        lock (_lock)
        {
            _arrayWriter ??= new PooledArrayWriter();
            _buffers ??= [];

            _arrayWriter.Reset();
            saga.StateSerializer.Serialize(state, _arrayWriter);

            var writtenMemory = _arrayWriter.WrittenMemory;

            var rentedArray = BufferPools.Rent(writtenMemory.Length);
            _buffers.Add(rentedArray);

            writtenMemory.CopyTo(rentedArray);

            var document = JsonDocument.Parse(rentedArray.AsMemory()[..writtenMemory.Length]);

            return document;
        }
    }

    private T? FromJsonDocument<T>(Saga saga, JsonDocument document)
    {
        lock (_lock)
        {
            _arrayWriter ??= new PooledArrayWriter();
            _arrayWriter.Reset();

            using var writer = new Utf8JsonWriter(_arrayWriter);
            document.WriteTo(writer);
            writer.Flush();

            var writtenMemory = _arrayWriter.WrittenMemory;

            return saga.StateSerializer.Deserialize<T>(writtenMemory) ?? default;
        }
    }

    private static Guid NewVersion()
    {
        return Guid.CreateVersion7();
    }

    /// <summary>
    /// Releases the documents held by tracked saga states, the pooled array writer, and all rented byte buffers.
    /// </summary>
    public void Dispose()
    {
        foreach (var document in _documents)
        {
            document.Dispose();
        }

        _documents.Clear();
        _arrayWriter?.Dispose();
        if (_buffers is not null)
        {
            foreach (var buffer in _buffers)
            {
                BufferPools.Return(buffer);
            }
        }
    }
}
