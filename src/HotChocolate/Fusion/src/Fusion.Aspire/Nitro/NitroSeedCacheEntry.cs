namespace HotChocolate.Fusion.Aspire.Nitro;

/// <summary>
/// A cached Fusion configuration that was validated as a Fusion archive.
/// </summary>
/// <param name="FilePath">
/// The full path of the cached Fusion archive.
/// </param>
/// <param name="DownloadedAt">
/// The point in time at which the Fusion configuration was downloaded, which tells the developer
/// how old a fallback is.
/// </param>
internal sealed record NitroSeedCacheEntry(string FilePath, DateTimeOffset DownloadedAt);
