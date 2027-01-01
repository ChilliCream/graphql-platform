using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// The fact that one answer of one call proves on the value that the call checked.
/// </summary>
internal sealed record AnswerProof(FlowValue Subject, string Fact, bool When, string Call)
{
    /// <summary>
    /// The call of a method that gives the answer, or <c>null</c> when a leaf gives it.
    /// </summary>
    public AnswerCallInfo? MethodCall { get; init; }

    public StepIdentityInfo? MethodOwner { get; init; }

    public bool ResultOnly { get; init; }

    public EquatableArray<string> PrivateScopes { get; init; }
}
