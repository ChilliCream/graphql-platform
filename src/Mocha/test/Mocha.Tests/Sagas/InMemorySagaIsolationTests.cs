using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mocha.Sagas;

namespace Mocha.Tests;

public sealed class InMemorySagaIsolationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_Should_RestoreNestedValues_When_LoadedStateMutates(bool saveChanges)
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
        if (saveChanges)
        {
            await store.SaveAsync(saga, update, ct);
        }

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveAsync_Should_ThrowAndStoreNothing_When_StateCannotBeSerialized(bool inTransaction)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new CallbackSaga();
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var state = new CallbackState { Callback = () => 1 };
        var transaction = inTransaction ? await store.StartTransactionAsync(ct) : null;

        // act
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => store.SaveAsync(saga, state, ct));
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        // assert
        Assert.Contains(typeof(Func<int>).FullName!, error.Message);
        Assert.Equal(0, storage.Count);
        Assert.Null(await store.LoadAsync<CallbackState>(saga, state.Id, ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveAsync_Should_PreservePreviousState_When_OverwriteFails(bool inTransaction)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new CallbackSaga();
        var store = new InMemorySagaStore(new InMemorySagaStateStorage());
        var transaction = inTransaction ? await store.StartTransactionAsync(ct) : null;
        var state = new CallbackState { State = "Pending" };
        await store.SaveAsync(saga, state, ct);
        state.State = "Changed";
        state.Callback = () => 1;

        // act
        await Assert.ThrowsAsync<NotSupportedException>(() => store.SaveAsync(saga, state, ct));
        var previous = await store.LoadAsync<CallbackState>(saga, state.Id, ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        var committed = await store.LoadAsync<CallbackState>(saga, state.Id, ct);

        // assert
        Assert.Equal("Pending", previous!.State);
        Assert.Equal("Pending", committed!.State);
    }

    [Fact]
    public async Task SaveAsync_Should_StoreCopy_When_SavedInstanceMutatesWithoutTransaction()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var state = new SeatState { Seats = [1] };

        // act
        await store.SaveAsync(saga, state, ct);
        state.Seats.Add(2);
        state.State = "Changed";

        // assert
        var loaded = await store.LoadAsync<SeatState>(saga, state.Id, ct);
        Assert.NotSame(state, loaded);
        Assert.Equal([1], loaded!.Seats);
        Assert.NotEqual("Changed", loaded.State);
        Assert.Equal([1], storage.Load<SeatState>(saga.Name, state.Id)!.Seats);
    }

    [Fact]
    public async Task LoadAsync_Should_ReturnIndependentCopies_When_CalledTwiceWithoutTransaction()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var store = new InMemorySagaStore(new InMemorySagaStateStorage());
        var state = new SeatState { Seats = [1] };
        await store.SaveAsync(saga, state, ct);

        // act
        var first = await store.LoadAsync<SeatState>(saga, state.Id, ct);
        first!.Seats.Add(2);
        var second = await store.LoadAsync<SeatState>(saga, state.Id, ct);

        // assert
        Assert.NotSame(first, second);
        Assert.Equal([1], second!.Seats);
    }

    [Fact]
    public async Task LoadAsync_Should_DropMembersTheSerializerSkips_When_StateIsReadBack()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new NoteSaga();
        var store = new InMemorySagaStore(new InMemorySagaStateStorage());
        var state = new NoteState { Text = "kept", Draft = "dropped" };
        state.Remember("dropped");
        await store.SaveAsync(saga, state, ct);

        // act
        var loaded = await store.LoadAsync<NoteState>(saga, state.Id, ct);

        // assert
        Assert.Equal(state.Id, loaded!.Id);
        Assert.Equal("kept", loaded.Text);
        Assert.Null(loaded.Draft);
        Assert.Null(loaded.Recall());
    }

    [Fact]
    public async Task LoadAsync_Should_CopySeed_When_StateWasSavedThroughStorage()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var seed = new SeatState { Seats = [5] };
        storage.Save(saga.Name, seed.Id, seed);

        // act
        var loaded = await store.LoadAsync<SeatState>(saga, seed.Id, ct);
        loaded!.Seats.Add(6);

        // assert
        Assert.NotSame(seed, loaded);
        Assert.Equal([5], seed.Seats);
        Assert.Same(seed, storage.Load<SeatState>(saga.Name, seed.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Load_Should_MatchOnlyTheSagaStateType_When_StateWasSavedThroughStore(
        bool useCustomSerializer)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = useCustomSerializer
            ? new SeatSaga { Serializer = new SeatSerializer() }
            : new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var state = new SeatState { Seats = [3] };
        await store.SaveAsync(saga, state, ct);

        // act
        var asBase = storage.Load<SagaStateBase>(saga.Name, state.Id);
        var asOther = storage.Load<NoteState>(saga.Name, state.Id);
        var asOtherThroughStore = await store.LoadAsync<NoteState>(saga, state.Id, ct);

        // assert
        Assert.Equal([3], Assert.IsType<SeatState>(asBase).Seats);
        Assert.Null(asOther);
        Assert.Null(asOtherThroughStore);
    }

    [Fact]
    public async Task LoadAsync_Should_ReturnNull_When_SeedHasAnotherType()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var seed = new NoteState { Text = "note" };
        storage.Save(saga.Name, seed.Id, seed);

        // act
        var loaded = await store.LoadAsync<SeatState>(saga, seed.Id, ct);

        // assert
        Assert.Null(loaded);
    }

    [Fact]
    public async Task LoadAsync_Should_ReturnSeed_When_SeedIsNotOfTheSagaStateType()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var seed = new NoteState { Text = "note" };
        storage.Save(saga.Name, seed.Id, seed);

        // act
        var loaded = await store.LoadAsync<SagaStateBase>(saga, seed.Id, ct);

        // assert
        Assert.Same(seed, loaded);
    }

    [Fact]
    public async Task LoadAsync_Should_ReadTypedState_When_SerializerReadsUntypedStateAsJsonElement()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga { Serializer = new JsonElementSerializer() };
        var store = new InMemorySagaStore(new InMemorySagaStateStorage());
        var state = new SeatState { Seats = [3] };
        await store.SaveAsync(saga, state, ct);

        // act
        var loaded = await store.LoadAsync<SeatState>(saga, state.Id, ct);
        var asOther = await store.LoadAsync<NoteState>(saga, state.Id, ct);

        // assert
        Assert.Equal([3], loaded!.Seats);
        Assert.Null(asOther);
    }

    [Fact]
    public async Task CommitAsync_Should_FailUntilReloaded_When_AnotherStoreCommittedAfterLoad()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var state = new SeatState { Seats = [1] };
        await new InMemorySagaStore(storage).SaveAsync(saga, state, ct);
        var first = new InMemorySagaStore(storage);
        var second = new InMemorySagaStore(storage);
        var firstTransaction = await first.StartTransactionAsync(ct);
        var secondTransaction = await second.StartTransactionAsync(ct);
        var firstState = await first.LoadAsync<SeatState>(saga, state.Id, ct);
        var secondState = await second.LoadAsync<SeatState>(saga, state.Id, ct);
        firstState!.Seats.Add(2);
        secondState!.Seats.Add(3);
        await first.SaveAsync(saga, firstState, ct);
        await second.SaveAsync(saga, secondState, ct);
        await firstTransaction.CommitAsync(ct);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => secondTransaction.CommitAsync(ct));
        var reloaded = await second.LoadAsync<SeatState>(saga, state.Id, ct);
        reloaded!.Seats.Add(3);
        await second.SaveAsync(saga, reloaded, ct);

        // assert
        var stored = await new InMemorySagaStore(storage).LoadAsync<SeatState>(saga, state.Id, ct);
        Assert.Equal(
            $"The state of saga '{saga.Name}' with id '{state.Id}' was modified concurrently.",
            error.Message);
        Assert.Equal([1, 2, 3], stored!.Seats);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteAsync_Should_FailAndKeepNewerState_When_AnotherStoreSavedAfterLoad(
        bool inTransaction)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var state = new SeatState { Seats = [1] };
        await new InMemorySagaStore(storage).SaveAsync(saga, state, ct);
        var updater = new InMemorySagaStore(storage);
        var deleter = new InMemorySagaStore(storage);
        var update = await updater.LoadAsync<SeatState>(saga, state.Id, ct);
        await deleter.LoadAsync<SeatState>(saga, state.Id, ct);
        update!.Seats.Add(2);
        await updater.SaveAsync(saga, update, ct);
        var transaction = inTransaction ? await deleter.StartTransactionAsync(ct) : null;

        // act
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () =>
            {
                await deleter.DeleteAsync(saga, state.Id, ct);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(ct);
                }
            });

        // assert
        var stored = await new InMemorySagaStore(storage).LoadAsync<SeatState>(saga, state.Id, ct);
        Assert.Equal([1, 2], stored!.Seats);
    }

    [Fact]
    public async Task SaveAsync_Should_OverwriteStoredState_When_StoreDidNotLoadIt()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = new SeatSaga();
        var storage = new InMemorySagaStateStorage();
        var seed = new SeatState { Seats = [1] };
        storage.Save(saga.Name, seed.Id, seed);
        var store = new InMemorySagaStore(storage);

        // act
        await store.SaveAsync(saga, new SeatState { Id = seed.Id, Seats = [2] }, ct);

        // assert
        var stored = await new InMemorySagaStore(storage).LoadAsync<SeatState>(saga, seed.Id, ct);
        Assert.Equal([2], stored!.Seats);
    }

    private sealed class SeatState : SagaStateBase
    {
        public List<int> Seats { get; set; } = [];
    }

    private sealed class CallbackState : SagaStateBase
    {
        public Func<int>? Callback { get; set; }
    }

    private sealed class CallbackSaga : Saga<CallbackState>
    {
        protected override void Configure(ISagaDescriptor<CallbackState> descriptor)
        {
        }
    }

    private sealed class NoteState : SagaStateBase
    {
        private string? _memory;

        public string? Text { get; set; }

        [JsonIgnore]
        public string? Draft { get; set; }

        public void Remember(string value) => _memory = value;

        public string? Recall() => _memory;
    }

    private sealed class NoteSaga : Saga<NoteState>
    {
        protected override void Configure(ISagaDescriptor<NoteState> descriptor)
        {
        }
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
            JsonSerializer.Serialize(json, message);
        }

        public void Serialize(object message, IBufferWriter<byte> writer)
            => Serialize((SeatState)message, writer);
    }

    private sealed class JsonElementSerializer : ISagaStateSerializer
    {
        public T? Deserialize<T>(ReadOnlyMemory<byte> body)
            => JsonSerializer.Deserialize<T>(body.Span);

        public object? Deserialize(ReadOnlyMemory<byte> body)
            => JsonSerializer.Deserialize<JsonElement>(body.Span);

        public void Serialize<T>(T message, IBufferWriter<byte> writer)
        {
            using var json = new Utf8JsonWriter(writer);
            JsonSerializer.Serialize(json, message);
        }

        public void Serialize(object message, IBufferWriter<byte> writer)
        {
            using var json = new Utf8JsonWriter(writer);
            JsonSerializer.Serialize(json, message, message.GetType());
        }
    }
}
