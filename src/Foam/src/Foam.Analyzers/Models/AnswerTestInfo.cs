using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// In one branch of a conditional, the variable has the answer. The first branch runs when the condition is true. The
/// condition reads the answer at <paramref name="Source"/>, which starts at the authored method.
/// </summary>
internal readonly record struct AnswerTestInfo(ValueReference? Name, TextSpan Source, bool Branch, bool Answer)
{
    /// <summary>
    /// The call of a method that gives the answer, when the condition tests it without a name.
    /// </summary>
    public TextSpan? Call => Name is null ? Source : null;
}
