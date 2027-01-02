using Mocha.Middlewares;

namespace Mocha.Transport.Postgres.Features;

/// <summary>
/// What the reports about the settlement of a delivery say after its receive context is gone.
/// </summary>
internal sealed class PostgresSettlement
{
    /// <summary>
    /// The envelope of the message, or <c>null</c> when none could be read.
    /// </summary>
    public MessageEnvelope? Envelope { get; set; }

    /// <summary>
    /// The consumer that failed, or <c>null</c> when none did.
    /// </summary>
    public Consumer? Consumer { get; set; }

    /// <summary>
    /// The number of the last consumer attempt of a failed delivery, or <c>null</c> when none ran.
    /// </summary>
    public int? Attempt { get; set; }
}
