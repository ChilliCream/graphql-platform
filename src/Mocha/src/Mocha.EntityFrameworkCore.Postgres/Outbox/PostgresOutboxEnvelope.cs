using Mocha.Middlewares;
using Npgsql;

namespace Mocha.Outbox;

internal static class PostgresOutboxEnvelope
{
    public static MessageEnvelope Read(NpgsqlDataReader reader, int ordinal)
        => MessageEnvelopeReader.Parse(reader.GetFieldValue<ReadOnlyMemory<byte>>(ordinal));
}
