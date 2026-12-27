using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// A call of a method whose answer proves <paramref name="Fact"/> on <paramref name="Value"/>. The spans start at the
/// authored method.
/// </summary>
internal sealed record AnswerCallInfo(TextSpan Call, TextSpan Value, string Fact);
