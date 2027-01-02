using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// An answer that proves a fact in a branch of the plan. <paramref name="Test"/> locates the condition in the authored
/// method, or is empty when another method tests the answer. <paramref name="Call"/> locates a proving call in this
/// method, or is <c>null</c> when a leaf or another body gives the answer.
/// </summary>
/// <remarks>
/// The generated plan lists these answers in a private constant. An analyzer sees the code of all generators, so it can
/// tell whether C# still selects a method with that proof, and whether the answer still decides the condition.
/// </remarks>
internal sealed record CountedAnswerInfo(TextSpan Test, AnswerCallInfo? Call)
{
    private const string MemberName = "__FoamCountedAnswers";

    public static string Write(IEnumerable<CountedAnswerInfo> answers)
    {
        var lines = answers.Select(static answer =>
            answer.Call is { } call
                ? $"{WriteSpan(answer.Test)} {WriteSpan(call.Call)} {WriteSpan(call.Value)} {call.Fact}"
                : WriteSpan(answer.Test));
        var text = SymbolDisplay.FormatLiteral(string.Join("\n", lines), quote: true);
        return $"private const string {MemberName} = {text};";

        static string WriteSpan(TextSpan span)
            => string.Format(CultureInfo.InvariantCulture, "{0} {1}", span.Start, span.Length);
    }

    /// <summary>
    /// Reads the answers that the generated plan lists. An authored member with the same name is no list.
    /// </summary>
    public static IEnumerable<CountedAnswerInfo> Read(INamedTypeSymbol owner, SyntaxTree? plan)
        => owner
            .GetMembers(MemberName)
            .OfType<IFieldSymbol>()
            .FirstOrDefault(field => field.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == plan))
            is { ConstantValue: string answers }
                ? answers.Split('\n').Select(ReadLine)
                : [];

    private static CountedAnswerInfo ReadLine(string line)
    {
        // The name of a generic type can contain spaces.
        var parts = line.Split([' '], 7);
        return new(ReadSpan(0), parts.Length == 2 ? null : new(ReadSpan(2), ReadSpan(4), parts[6]));

        TextSpan ReadSpan(int index)
            => new(
                int.Parse(parts[index], CultureInfo.InvariantCulture),
                int.Parse(parts[index + 1], CultureInfo.InvariantCulture));
    }
}
