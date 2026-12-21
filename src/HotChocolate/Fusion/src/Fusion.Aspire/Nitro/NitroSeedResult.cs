namespace HotChocolate.Fusion.Aspire.Nitro;

/// <summary>
/// Describes where the Fusion configuration that a gateway composes against came from.
/// </summary>
internal enum NitroSeedOutcome
{
    /// <summary>
    /// A fresh Fusion configuration was downloaded from Nitro.
    /// </summary>
    Downloaded,

    /// <summary>
    /// A fresh Fusion configuration could not be fetched, so the last cached one is used.
    /// </summary>
    ServedFromCache,

    /// <summary>
    /// Nitro has no Fusion configuration for the requested API and stage yet.
    /// </summary>
    NotFound,

    /// <summary>
    /// A fresh Fusion configuration could not be fetched and no cached one exists.
    /// </summary>
    Unavailable
}

/// <summary>
/// The Fusion configuration that a gateway composes against.
/// </summary>
/// <param name="Outcome">
/// Where the Fusion configuration came from.
/// </param>
/// <param name="FilePath">
/// The full path of the Fusion archive, or <c>null</c> when <paramref name="Outcome"/> is
/// <see cref="NitroSeedOutcome.NotFound"/> or <see cref="NitroSeedOutcome.Unavailable"/>.
/// </param>
/// <param name="DownloadedAt">
/// The point in time at which the Fusion configuration was downloaded, or <c>null</c> when
/// <paramref name="Outcome"/> is <see cref="NitroSeedOutcome.NotFound"/> or
/// <see cref="NitroSeedOutcome.Unavailable"/>.
/// </param>
/// <param name="Message">
/// The reason why a fresh Fusion configuration could not be fetched. It is <c>null</c> when
/// <paramref name="Outcome"/> is <see cref="NitroSeedOutcome.Downloaded"/>, and it is the message
/// to fail the gateway with when <paramref name="Outcome"/> is
/// <see cref="NitroSeedOutcome.Unavailable"/>.
/// </param>
internal sealed record NitroSeedResult(
    NitroSeedOutcome Outcome,
    string? FilePath,
    DateTimeOffset? DownloadedAt,
    string? Message);
