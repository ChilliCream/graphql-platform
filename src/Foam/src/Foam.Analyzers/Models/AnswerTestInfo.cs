namespace Foam.Analyzers.Models;

/// <summary>
/// In one branch of a conditional, the variable has the answer. The first branch runs when the condition is true.
/// </summary>
internal readonly record struct AnswerTestInfo(ValueReference Name, bool Branch, bool Answer);
