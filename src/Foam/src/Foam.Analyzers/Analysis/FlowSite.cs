namespace Foam.Analyzers.Analysis;

/// <summary>
/// Where an operation is analyzed: the facts known before it and the region it runs in.
/// </summary>
internal readonly record struct FlowSite(FlowState State, Region Region);
