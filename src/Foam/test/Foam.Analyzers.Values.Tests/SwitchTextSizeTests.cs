namespace Foam.Analyzers.Tests;

/// <summary>
/// The copy of a switch arm states the tests that lead to it again. The generated text of a long switch still grows
/// with the number of its arms, not with their square.
/// </summary>
public sealed class SwitchTextSizeTests
{
    private const string Constant = "Id switch { ARMS, _ => Show(\"n\") }";
    private const string Error = "Fail(Id).OrElse(e => e switch { ARMS, _ => Show(\"n\") })";

    [Theory]
    [InlineData(Constant, "NUMBER when s != null && s.Length > NUMBER => Show(s + NUMBER)")]
    [InlineData(Constant, "NUMBER when s is null || s.Length > NUMBER => Show(s + NUMBER)")]
    [InlineData(Constant, "NUMBER when string.IsNullOrEmpty(s) => Show(s + NUMBER)")]
    [InlineData(Constant, "< NUMBER when s != null && s.Length > NUMBER => Show(s + NUMBER)")]
    [InlineData(Constant, "_ when s != null && s.Length > NUMBER => Show(s + NUMBER)")]
    [InlineData("s switch { ARMS, _ => Show(\"n\") }", "\"NUMBER\" when s != null && Id > NUMBER => Show(s + NUMBER)")]
    public void Generate_Should_GrowWithTheArms_When_GuardsTestTheValue(string choice, string arm)
        => AssertLinear(count => Generate(choice, arm, count).Length);

    // The switch itself passes on each variable for every arm, so only the size of the restated tests is linear here.
    [Theory]
    [InlineData("s switch { ARMS, _ => Show(\"n\") }", "{ Length: NUMBER } t when t != null => Show(s + t + NUMBER)")]
    [InlineData("(Id, s) switch { ARMS, _ => Show(\"n\") }", "(NUMBER, var t) when t != null => Show(s + t)")]
    [InlineData(Error, "Late { Code: NUMBER } l when l.Note != null && s != null => Show(s + l.Note)")]
    [InlineData(Error, "Late l when l.Code > NUMBER && s != null => Show(s + l.Note)")]
    public void Generate_Should_StateTestsThatGrowWithTheArms_When_AnArmDeclaresAVariable(string choice, string arm)
        => AssertLinear(count => MeasureTests(choice, arm, count));

    // Every guard says something else here, so each arm needs all of those before it.
    [Fact]
    public void Generate_Should_StillStateTestsThatGrowWithTheSquareOfTheArms_When_EveryGuardDiffers()
        => Assert.InRange(
            ReadGrowth(static count =>
                MeasureTests(Constant, "_ when s is { Length: var vNUMBER } && vNUMBER > 3 => Show(s)", count)),
            3.5,
            4.5);

    private static void AssertLinear(Func<int, int> measure) => Assert.InRange(ReadGrowth(measure), 1.9, 2.1);

    // Twice as many new arms need twice the text. The ratio is 4 for text that grows with the square.
    private static double ReadGrowth(Func<int, int> measure)
    {
        var medium = measure(20);
        return (double)(measure(40) - medium) / (medium - measure(10));
    }

    private static int MeasureTests(string choice, string arm, int count)
        => Generate(choice, arm, count)
            .Split('\n')
            .Where(static line => line.StartsWith("__FoamAssume(", StringComparison.Ordinal))
            .Sum(static line => line.Length);

    private static string Generate(string choice, string arm, int count)
    {
        var arms = Enumerable
            .Range(0, count)
            .Select(i => arm.Replace("NUMBER", (100 + i).ToString(), StringComparison.Ordinal));
        var body = choice.Replace("ARMS", string.Join(", ", arms), StringComparison.Ordinal);
        var run = new CompilationTest(
            $$"""
            using Foam;
            using static App.SExtensions;
            using static Foam.Flow;
            namespace App;
            public sealed record Late(string? Note, int Code);
            public static partial class S
            {
                [Step] public partial record FindName(int Id) { private string? Execute() => Id > 0 ? "n" + Id : null; }
                [Step] public partial record Show(string Text) { private string Execute() => Text; }
                [Step] public partial record Fail(int Id)
                {
                    private Result<string> Execute() => Id == 0 ? Ok("x") : Error(new Late("late", Id));
                }
            }
            [Step] public partial record Caller(int Id)
            {
                private IStep<string> Execute() => FindName(Id).Then(s => {{body}});
            }
            """).Run();
        run.AssertValid();
        return string.Concat(run.Result.GeneratedSources.Select(static source => source.SourceText.ToString()));
    }
}
