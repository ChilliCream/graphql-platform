using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mocha.EntityFrameworkCore.Postgres;

namespace Mocha.Outbox;

/// <summary>
/// Configures the EF Core entity mapping for <see cref="OutboxMessage"/> using default Postgres
/// table and column names from <see cref="OutboxTableInfo"/>.
/// </summary>
internal sealed class PostgresOutboxMessageEntityConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    // Use default values from OutboxTableInfo as the source of truth
    private static readonly OutboxTableInfo s_defaults = new();

    /// <summary>
    /// Gets the shared singleton instance of the outbox message entity configuration.
    /// </summary>
    public static PostgresOutboxMessageEntityConfiguration Instance { get; } = new();

    /// <summary>
    /// Configures the outbox message entity with table name, primary key, indexes, and column mappings.
    /// </summary>
    /// <param name="builder">The entity type builder for <see cref="OutboxMessage"/>.</param>
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable(s_defaults.Table);

        builder.HasKey(e => e.Id).HasName(s_defaults.IxPrimaryKey);

        builder.HasIndex(x => x.CreatedAt).HasDatabaseName(s_defaults.IxCreatedAt).IsDescending();

        builder.HasIndex(x => x.TimesSent).HasDatabaseName(s_defaults.IxTimesSent);

        builder.HasIndex(x => new { x.TransactionId, x.Id }).HasDatabaseName(s_defaults.IxTransactionId);

        builder
            .HasIndex(x => new { x.OrderingKey, x.SequenceNumber })
            .HasDatabaseName(s_defaults.IxOrderingKey)
            .HasFilter($"\"{s_defaults.OrderingKey}\" IS NOT NULL");

        builder.Property(x => x.Id).HasColumnName(s_defaults.Id);
        builder
            .Property(x => x.Envelope)
            .HasColumnName(s_defaults.Envelope)
            .HasColumnType("json")
            .HasConversion(
                static envelope => envelope.RootElement.GetRawText(),
                static json => JsonDocument.Parse(json, default));
        builder.Property(x => x.TimesSent).HasColumnName(s_defaults.TimesSent);
        builder.Property(x => x.CreatedAt).HasColumnName(s_defaults.CreatedAt);
        builder.Property(x => x.TransactionId).HasColumnName(s_defaults.TransactionId);
        builder.Property(x => x.OrderingKey).HasColumnName(s_defaults.OrderingKey);
        builder
            .Property(x => x.SequenceNumber)
            .HasColumnName(s_defaults.SequenceNumber)
            .UseIdentityByDefaultColumn();
    }
}
