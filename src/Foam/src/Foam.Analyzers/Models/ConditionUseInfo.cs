using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal readonly record struct ConditionUseInfo(string Name, TextSpan Span, ConditionUseFlags Flags);
