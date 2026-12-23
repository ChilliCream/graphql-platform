using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class OutboxEntityConfigurationTests
{
    [Fact]
    public void Configure_Should_MapOutboxSchema_When_Applied()
    {
        // arrange
        var entityType = GetOutboxMessageEntityType();

        // act
        var columns = entityType.GetProperties()
            .OrderBy(property => property.GetColumnName(), StringComparer.Ordinal)
            .Select(property => (property.GetColumnName(), property.GetColumnType(), property.IsNullable))
            .ToArray();
        var indexes = entityType.GetIndexes()
            .OrderBy(index => index.GetDatabaseName(), StringComparer.Ordinal)
            .Select(index => (index.GetDatabaseName(), index.IsUnique))
            .ToArray();

        // assert
        Assert.Equal(
            [
                ("created_at", "timestamp with time zone", false),
                ("envelope", "json", false),
                ("id", "uuid", false),
                ("ordering_key", "text", true),
                ("sequence_number", "bigint", false),
                ("times_sent", "integer", false),
                ("transaction_id", "uuid", true)
            ],
            columns);
        Assert.Equal(
            [
                ("ix_outbox_messages_created_at", false),
                ("ix_outbox_messages_ordering_key", false),
                ("ix_outbox_messages_times_sent", false),
                ("ix_outbox_messages_transaction_id", false)
            ],
            indexes);
    }

    [Fact]
    public void Configure_Should_SetTableName_When_Applied()
    {
        var entityType = GetOutboxMessageEntityType();

        Assert.Equal("outbox_messages", entityType.GetTableName());
    }

    [Fact]
    public void Configure_Should_SetPrimaryKey_When_Applied()
    {
        var entityType = GetOutboxMessageEntityType();
        var pk = entityType.FindPrimaryKey()!;

        var pkProperty = Assert.Single(pk.Properties);
        Assert.Equal(nameof(OutboxMessage.Id), pkProperty.Name);
    }

    [Fact]
    public void Configure_Should_MapJsonDocumentEnvelope_When_Applied()
    {
        // arrange
        var entityType = GetOutboxMessageEntityType();

        // act
        var envelopeProp = entityType.FindProperty(nameof(OutboxMessage.Envelope))!;

        // assert
        Assert.Equal(typeof(JsonDocument), envelopeProp.ClrType);
        Assert.Equal("json", envelopeProp.GetColumnType());
    }

    [Fact]
    public void Configure_Should_CreateCreatedAtIndex_When_Applied()
    {
        var entityType = GetOutboxMessageEntityType();
        var createdAtProp = entityType.FindProperty(nameof(OutboxMessage.CreatedAt))!;
        var index = entityType.FindIndex(createdAtProp)!;

        Assert.Equal("ix_outbox_messages_created_at", index.GetDatabaseName());

        Assert.NotNull(index.IsDescending);
        Assert.Empty(index.IsDescending);
    }

    [Fact]
    public void Configure_Should_CreateTimesSentIndex_When_Applied()
    {
        var entityType = GetOutboxMessageEntityType();
        var timesSentProp = entityType.FindProperty(nameof(OutboxMessage.TimesSent))!;
        var index = entityType.FindIndex(timesSentProp)!;

        Assert.Equal("ix_outbox_messages_times_sent", index.GetDatabaseName());
    }

    [Fact]
    public void Configure_Should_SetColumnNames_When_Applied()
    {
        var entityType = GetOutboxMessageEntityType();

        Assert.Equal("id", entityType.FindProperty(nameof(OutboxMessage.Id))!.GetColumnName());
        Assert.Equal("envelope", entityType.FindProperty(nameof(OutboxMessage.Envelope))!.GetColumnName());
        Assert.Equal("times_sent", entityType.FindProperty(nameof(OutboxMessage.TimesSent))!.GetColumnName());
        Assert.Equal("created_at", entityType.FindProperty(nameof(OutboxMessage.CreatedAt))!.GetColumnName());
    }

    [Fact]
    public void Configure_Should_MapNullableTransactionIdColumn_When_Applied()
    {
        var entityType = GetOutboxMessageEntityType();
        var transactionIdProp = entityType.FindProperty(nameof(OutboxMessage.TransactionId))!;

        Assert.Equal("transaction_id", transactionIdProp.GetColumnName());
        Assert.True(transactionIdProp.IsNullable);
    }

    [Fact]
    public void Configure_Should_CreateTransactionIdIndex_When_Applied()
    {
        var entityType = GetOutboxMessageEntityType();
        var transactionIdProp = entityType.FindProperty(nameof(OutboxMessage.TransactionId))!;
        var idProp = entityType.FindProperty(nameof(OutboxMessage.Id))!;
        var index = entityType.FindIndex([transactionIdProp, idProp])!;

        Assert.Equal("ix_outbox_messages_transaction_id", index.GetDatabaseName());
    }

    [Fact]
    public void Configure_Should_CreateOrderingKeyIndexForKeyedRows_When_Applied()
    {
        var entityType = GetOutboxMessageEntityType();
        var orderingKeyProp = entityType.FindProperty(nameof(OutboxMessage.OrderingKey))!;
        var sequenceNumberProp = entityType.FindProperty(nameof(OutboxMessage.SequenceNumber))!;
        var index = entityType.FindIndex([orderingKeyProp, sequenceNumberProp])!;

        Assert.Equal("ix_outbox_messages_ordering_key", index.GetDatabaseName());
        Assert.Equal("\"ordering_key\" IS NOT NULL", index.GetFilter());
    }

    [Fact]
    public void Model_Should_AssignSequenceNumberInDatabase_When_OutboxMessageIsMappedByDbSetOnly()
    {
        // arrange
        var options = new DbContextOptionsBuilder<DbSetOnlyContext>().UseTestNpgsql("Host=localhost").Options;
        using var context = new DbSetOnlyContext(options);

        // act
        var property = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(OutboxMessage))!
            .FindProperty(nameof(OutboxMessage.SequenceNumber))!;

        // assert
        Assert.Equal(ValueGenerated.OnAdd, property.ValueGenerated);
        Assert.Equal(NpgsqlValueGenerationStrategy.IdentityByDefaultColumn, property.GetValueGenerationStrategy());
    }

    private static IEntityType GetOutboxMessageEntityType()
    {
        var model = CreateModel();
        return model.FindEntityType(typeof(OutboxMessage))!;
    }

    private static IModel CreateModel()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>().UseTestNpgsql("Host=localhost").Options;
        using var context = new TestDbContext(options);
        return context.GetService<IDesignTimeModel>().Model;
    }

    private sealed class DbSetOnlyContext(DbContextOptions<DbSetOnlyContext> options) : DbContext(options)
    {
        public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    }
}
