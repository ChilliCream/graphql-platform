namespace HotChocolate.Fusion.Aspire.Nitro;

/// <summary>
/// Describes the outcome of resolving a Nitro API by its ID.
/// </summary>
internal enum NitroApiLookupStatus
{
    /// <summary>
    /// The API exists and its name was resolved.
    /// </summary>
    Found,

    /// <summary>
    /// Nitro knows no API with the requested ID.
    /// </summary>
    NotFound,

    /// <summary>
    /// The lookup itself failed, so whether the API exists is unknown.
    /// </summary>
    Failed
}

/// <summary>
/// The outcome of resolving a Nitro API by its ID.
/// </summary>
/// <param name="Status">
/// Whether the API exists.
/// </param>
/// <param name="Name">
/// The name of the API, set when <paramref name="Status"/> is
/// <see cref="NitroApiLookupStatus.Found"/>.
/// </param>
internal sealed record NitroApiLookupResult(NitroApiLookupStatus Status, string? Name)
{
    public static NitroApiLookupResult NotFound { get; } = new(NitroApiLookupStatus.NotFound, Name: null);

    public static NitroApiLookupResult Failed { get; } = new(NitroApiLookupStatus.Failed, Name: null);

    public static NitroApiLookupResult Found(string name) => new(NitroApiLookupStatus.Found, name);
}
