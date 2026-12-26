using Foam.Analyzers.Analysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Foam binds copied code again with the types of the plan to find the writes in it. The uses in a block, or in an
/// expression, share one binding, so the work grows with the code and not with its square.
/// </summary>
public sealed class LinkedCodeTests
{
    private const string Source = """
        using Foam;
        using static Foam.Flow;
        using static Probe.Steps;

        namespace Probe;

        public struct Cell { public int X; }
        public sealed record Crate(int Size)
        {
            public string Text(Cell cell) => "t" + cell.X;
            public int[] Items(Cell cell) => [cell.X];
        }
        public sealed class Lines
        {
            private int _count;
            public Lines Add(string line) { _count += line.Length; return this; }
            public override string ToString() => "" + _count;
        }
        [Step] public partial record GetCrate(int Id) { private Crate Execute() => new(Id); }
        [Step] public partial record GetCell(int Id) { private Cell Execute() => new() { X = Id }; }
        [Step] public partial record Show(string Value) { private string Execute() => Value; }
        [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {BODY}; }
        """;

    [Theory]
    [InlineData("var v{0} = c.Text(s);")]
    [InlineData("var v{0} = c.Text(s); n += v{0}.Length + c.Text(s).Length;")]
    [InlineData("n += c.Text(s).Length;")]
    [InlineData("foreach (var i in c.Items(s)) {{ n += i; }}")]
    [InlineData("if (n >= {0}) {{ var v = c.Text(s); n += v.Length; }}")]
    public void Generate_Should_BindABlockOnce_When_ManyStatementsPassAValueToACall(string line)
    {
        foreach (var count in new[] { 50, 100, 200 })
        {
            // act
            var bound = ReadBoundCode(
                $"Ok(1).Map(x => {{ var n = 0; {Repeat(line, count, " ")} return \"\" + n; }})");

            // assert
            Assert.Single(bound);
        }
    }

    [Theory]
    [InlineData("new Lines()", ".Add(c.Text(s).Trim())", ".ToString()")]
    [InlineData("\"\"", " + c.Text(s).PadLeft({0})", "")]
    public void Generate_Should_BindAnExpressionOnce_When_ManyOfItsCallsTakeAValue(
        string start,
        string part,
        string end)
    {
        foreach (var count in new[] { 50, 100, 200 })
        {
            // arrange
            var value = start + Repeat(part, count, "") + end;

            // act
            var projected = ReadBoundCode($"Ok(1).Map(x => {value})");
            var passed = ReadBoundCode($"Show({value})");

            // assert
            Assert.Equal(value, Assert.Single(projected));
            Assert.Equal(value, Assert.Single(passed));
        }
    }

    [Fact]
    public void Generate_Should_BindEachArgumentOnce_When_ManyStepsPassAValueToACall()
    {
        const string argument = "c.Text(s).PadLeft(1) + c.Text(s).PadLeft(2)";
        foreach (var count in new[] { 50, 100, 200 })
        {
            // act
            var bound = ReadBoundCode(
                $"from t0 in Show(\"\") {Repeat($"from t{{0}} in Show({argument})", count, " ")} select t{count}");

            // assert
            Assert.Equal(Enumerable.Repeat(argument, count), bound);
        }
    }

    private static string Repeat(string format, int count, string separator)
        => string.Join(separator, Enumerable.Range(1, count).Select(i => string.Format(format, i)));

    private static List<string> ReadBoundCode(string step)
    {
        var body = step.StartsWith("from", StringComparison.Ordinal)
            ? $"from c in GetCrate(1) from s in GetCell(1) {step}"
            : $"GetCrate(1).Then(c => GetCell(1).Then(s => {step}))";
        var test = new CompilationTest(Source.Replace("{BODY}", body));
        var bound = new List<string>();
        var previous = ComputedPlanTypes.LinkHook.Value;
        RunResult run;
        try
        {
            ComputedPlanTypes.LinkHook.Value = code => bound.Add(code.ToString());
            run = test.Run();
        }
        finally
        {
            ComputedPlanTypes.LinkHook.Value = previous;
        }
        run.AssertValid();
        return bound;
    }
}
