namespace Foam.Analyzers.Models;

/// <summary>
/// The step list class of a referenced project, and the extern alias that its name needs, if any.
/// </summary>
internal readonly record struct ReferencedStepListInfo(string Type, string? ExternAlias);
