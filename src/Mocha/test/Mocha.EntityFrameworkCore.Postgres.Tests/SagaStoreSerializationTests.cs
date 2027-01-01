using System.Buffers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Sagas;
using Mocha.Sagas.EfCore;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class SagaStoreSerializationTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadAsync_Should_PreserveConcreteState_When_UsingCustomSerializer(
        bool useRawSql)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseTestNpgsql(connectionString)
            .Options;
        await using var context = new TestDbContext(options);
        await context.Database.EnsureCreatedAsync(ct);
        ISagaStore store = useRawSql
            ? new PostgresSagaStore(
                context,
                PostgresSagaStoreQueries.From(new SagaStateTableInfo()),
                TimeProvider.System)
            : new DbContextSagaStore(context);
        using var storeDisposal = (IDisposable)store;
        var saga = new TestSaga(new CustomSerializer());
        var state = new TestSagaState { Data = "reserved" };
        await store.SaveAsync(saga, state, ct);
        context.ChangeTracker.Clear();

        // act
        var loaded = await store.LoadAsync<TestSagaState>(saga, state.Id, ct);
        var asBase = await store.LoadAsync<SagaStateBase>(saga, state.Id, ct);
        var asOther = await store.LoadAsync<OtherState>(saga, state.Id, ct);

        // assert
        Assert.Equal("reserved", loaded!.Data);
        Assert.Equal("reserved", Assert.IsType<TestSagaState>(asBase).Data);
        Assert.Null(asOther);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadAsync_Should_ReadTypedState_When_SerializerReadsUntypedStateAsJsonElement(
        bool useRawSql)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseTestNpgsql(connectionString)
            .Options;
        await using var context = new TestDbContext(options);
        await context.Database.EnsureCreatedAsync(ct);
        ISagaStore store = useRawSql
            ? new PostgresSagaStore(
                context,
                PostgresSagaStoreQueries.From(new SagaStateTableInfo()),
                TimeProvider.System)
            : new DbContextSagaStore(context);
        using var storeDisposal = (IDisposable)store;
        var saga = new TestSaga(new JsonElementSerializer());
        var state = new TestSagaState { Data = "reserved" };
        await store.SaveAsync(saga, state, ct);
        context.ChangeTracker.Clear();

        // act
        var loaded = await store.LoadAsync<TestSagaState>(saga, state.Id, ct);
        var asOther = await store.LoadAsync<OtherState>(saga, state.Id, ct);

        // assert
        Assert.Equal("reserved", loaded!.Data);
        Assert.Null(asOther);
    }

    private sealed class OtherState : SagaStateBase;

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

    private sealed class CustomSerializer : ISagaStateSerializer
    {
        public T? Deserialize<T>(ReadOnlyMemory<byte> body)
            => JsonSerializer.Deserialize<T>(body.Span);

        public object? Deserialize(ReadOnlyMemory<byte> body) => Deserialize<TestSagaState>(body);

        public void Serialize<T>(T message, IBufferWriter<byte> writer)
        {
            using var json = new Utf8JsonWriter(writer);
            JsonSerializer.Serialize(json, message);
        }

        public void Serialize(object message, IBufferWriter<byte> writer)
            => Serialize((TestSagaState)message, writer);
    }
}
