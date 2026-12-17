using System.Buffers;
using System.Text.Json;
using Mocha.Sagas;

namespace Mocha.Tests;

public sealed class InMemorySagaIsolationTests
{
    [Fact]
    public async Task Rollback_Should_RestoreNestedValues_When_LoadedStateMutates()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var state = new SeatState { Seats = [1] };
        await store.SaveAsync(saga, state, ct);

        // act
        var transaction = await store.StartTransactionAsync(ct);
        var update = await store.LoadAsync<SeatState>(saga, state.Id, ct);
        update!.Seats.Add(9);
        await store.SaveAsync(saga, update, ct);
        await transaction.RollbackAsync(ct);

        // assert
        var next = new InMemorySagaStore(storage);
        var loaded = await next.LoadAsync<SeatState>(saga, state.Id, ct);
        Assert.NotSame(update, loaded);
        Assert.Equal([1], loaded!.Seats);
    }

    [Fact]
    public async Task Commit_Should_UseConfiguredSerializerAndIgnoreUnsavedChanges_When_StateIsReadBack()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var serializer = new SeatSerializer();
        var saga = new SeatSaga { Serializer = serializer };
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var state = new SeatState { Seats = [7] };

        // act
        var transaction = await store.StartTransactionAsync(ct);
        await store.SaveAsync(saga, state, ct);
        state.Seats.Add(8);
        var staged = await store.LoadAsync<SeatState>(saga, state.Id, ct);
        staged!.Seats.Add(9);
        await transaction.CommitAsync(ct);
        var first = await store.LoadAsync<SeatState>(saga, state.Id, ct);
        first!.Seats.Add(10);
        var second = await store.LoadAsync<SeatState>(saga, state.Id, ct);

        // assert
        Assert.Equal(1, serializer.Writes);
        Assert.Equal(3, serializer.Reads);
        Assert.Equal([7], second!.Seats);
        Assert.Equal([7], storage.Load<SeatState>(saga.Name, state.Id)!.Seats);
    }

    [Fact]
    public async Task Delete_Should_PreserveOrRemoveStoredValues_When_RolledBackOrCommitted()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var store = new InMemorySagaStore(new InMemorySagaStateStorage());
        var state = new SeatState { Seats = [4] };
        await store.SaveAsync(saga, state, ct);

        // act
        var first = await store.StartTransactionAsync(ct);
        var update = await store.LoadAsync<SeatState>(saga, state.Id, ct);
        update!.Seats.Clear();
        await store.DeleteAsync(saga, state.Id, ct);
        await first.RollbackAsync(ct);
        var preserved = await store.LoadAsync<SeatState>(saga, state.Id, ct);
        var second = await store.StartTransactionAsync(ct);
        await store.DeleteAsync(saga, state.Id, ct);
        await second.CommitAsync(ct);

        // assert
        Assert.Equal([4], preserved!.Seats);
        Assert.Null(await store.LoadAsync<SeatState>(saga, state.Id, ct));
    }

    private sealed class SeatState : SagaStateBase
    {
        public List<int> Seats { get; set; } = [];
    }

    private sealed class SeatSaga : Saga<SeatState>
    {
        public ISagaStateSerializer Serializer
        {
            init => StateSerializer = value;
        }

        protected override void Configure(ISagaDescriptor<SeatState> descriptor)
        {
        }
    }

    private sealed class SeatSerializer : ISagaStateSerializer
    {
        public int Writes { get; private set; }

        public int Reads { get; private set; }

        public T? Deserialize<T>(ReadOnlyMemory<byte> body)
        {
            Reads++;
            return JsonSerializer.Deserialize<T>(body.Span);
        }

        public object? Deserialize(ReadOnlyMemory<byte> body) => Deserialize<SeatState>(body);

        public void Serialize<T>(T message, IBufferWriter<byte> writer)
        {
            Writes++;
            using var json = new Utf8JsonWriter(writer);
            JsonSerializer.Serialize(json, (SeatState)(object)message!);
        }

        public void Serialize(object message, IBufferWriter<byte> writer)
            => Serialize((SeatState)message, writer);
    }
}
