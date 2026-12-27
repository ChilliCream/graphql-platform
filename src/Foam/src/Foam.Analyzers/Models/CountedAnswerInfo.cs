using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// A call of a method whose answer proves <paramref name="Fact"/> on <paramref name="Value"/> in the plan. The spans
/// start at the authored method.
/// </summary>
/// <remarks>
/// The generated plan lists these calls in a private constant. An analyzer sees the code of all generators, so it can
/// tell whether C# still selects a method with that proof.
/// </remarks>
internal sealed record CountedAnswerInfo(TextSpan Call, TextSpan Value, string Fact)
{
    private const string MemberName = "__FoamCountedAnswers";

    public static string Write(IEnumerable<CountedAnswerInfo> answers)
    {
        var lines = answers.Select(static answer =>
            string.Format(
                CultureInfo.InvariantCulture,
                "{0} {1} {2} {3} {4}",
                answer.Call.Start,
                answer.Call.Length,
                answer.Value.Start,
                answer.Value.Length,
                answer.Fact));
        var text = SymbolDisplay.FormatLiteral(string.Join("\n", lines), quote: true);
        return $"private const string {MemberName} = {text};";
    }

    public static IEnumerable<CountedAnswerInfo> Read(INamedTypeSymbol owner)
        => owner.GetMembers(MemberName).FirstOrDefault() is IFieldSymbol { ConstantValue: string answers }
            ? answers.Split('\n').Select(ReadLine)
            : [];

    private static CountedAnswerInfo ReadLine(string line)
    {
        // The name of a generic type can contain spaces.
        var parts = line.Split([' '], 5);
        return new(new(ReadNumber(0), ReadNumber(1)), new(ReadNumber(2), ReadNumber(3)), parts[4]);

        int ReadNumber(int index) => int.Parse(parts[index], CultureInfo.InvariantCulture);
    }
}
