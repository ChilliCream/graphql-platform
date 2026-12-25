using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// What C# does with a call whose name belongs to several steps: it picks one, or finds no better one among the tied.
/// </summary>
internal sealed record OverloadInfo(StepIdentityInfo? Selected, EquatableArray<StepIdentityInfo> Tied)
{
    /// <summary>
    /// Gets the method that C# binds the call to before the factories are generated, if it is not a factory itself.
    /// </summary>
    public string? Helper { get; init; }
}
