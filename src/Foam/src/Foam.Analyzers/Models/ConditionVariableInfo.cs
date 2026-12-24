using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal readonly record struct ConditionVariableInfo(string Name, TextSpan Identifier, bool IsPatternVariable);
