namespace Foam.Analyzers.Models;

/// <summary>
/// A fact that a leaf proves on an input only when its answer is <paramref name="When"/>.
/// </summary>
internal sealed record AnswerProofInfo(string Fact, bool When)
{
    /// <summary>
    /// Gets whether <see cref="Fact"/> is the name of a type parameter whose type argument is the fact.
    /// </summary>
    public bool IsOpen { get; init; }
}
