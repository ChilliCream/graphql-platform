namespace HotChocolate.Fusion.Configuration;

/// <summary>
/// Implement this interface to provide access to a Fusion configuration storage.
/// </summary>
public interface IFusionConfigurationProvider
    : IObservable<FusionConfiguration>
    , IAsyncDisposable
{
    /// <summary>
    /// Gets the latest available version of the Fusion configuration.
    /// </summary>
    FusionConfiguration? Configuration { get; }
}
