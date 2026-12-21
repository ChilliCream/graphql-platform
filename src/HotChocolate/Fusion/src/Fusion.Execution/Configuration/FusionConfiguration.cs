using HotChocolate.Buffers;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Configuration;

/// <summary>
/// The Fusion configuration consists of the Fusion execution schema document and
/// the Fusion execution schema settings.
/// </summary>
/// <param name="Schema">
/// The Fusion execution schema document.
/// </param>
/// <param name="Settings">
/// The Fusion execution schema settings.
/// </param>
public sealed record FusionConfiguration(
    DocumentNode Schema,
    JsonDocumentOwner Settings)
    : IDisposable
{
    public string? PlanningFingerprint { get; init; }

    public void Dispose() => Settings.Dispose();
}
