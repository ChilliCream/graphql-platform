namespace Foam.Analyzers.Analysis;

/// <summary>
/// The fact that one answer of one call proves on the value that the call checked.
/// </summary>
internal sealed record AnswerProof(FlowValue Subject, string Fact, bool When, string Call);
