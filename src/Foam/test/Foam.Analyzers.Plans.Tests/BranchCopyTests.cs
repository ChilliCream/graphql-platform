using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The copy of a branch must build without a warning wherever the authored composition does, or the generator reports
/// why it cannot copy the expression.
/// </summary>
public class BranchCopyTests
{
    [Theory]
    [InlineData("Text is Report.Fixed ? Steps.Val(1).Then<int, int>(Report => Steps.Read(Text + Report)) : Flow.Ok(0)")]
    [InlineData(
        "Text is (Report.Fixed) ? Steps.Val(1).Then<int, int>(Report => Steps.Read(Text + Report)) : Flow.Ok(0)")]
    [InlineData(
        "Text is not Report.Fixed ? Flow.Ok(0) : Steps.Val(1).Then<int, int>(Report => Steps.Read(Text + Report))")]
    [InlineData(
        "Text is \"b\" or Report.Fixed ? Steps.Val(1).Then<int, int>(Report => Steps.Read(Text + Report)) : Flow.Ok(0)")]
    [InlineData("Text is Fixed ? Steps.Val(1).Then<int, int>(Fixed => Steps.Read(Text + Fixed)) : Flow.Ok(0)")]
    [InlineData("Text is Fixed + \"x\" ? Flow.Ok(0) : Steps.Val(1).Then<int, int>(Fixed => Steps.Read(Text + Fixed))")]
    [InlineData("Text is Shop.Names.First ? Steps.Val(1).Then<int, int>(Shop => Steps.Read(Text + Shop)) : Flow.Ok(0)")]
    [InlineData("Text is Names.First ? Steps.Val(1).Then<int, int>(Names => Steps.Read(Text + Names)) : Flow.Ok(0)")]
    [InlineData(
        "Text is Outer<int>.Inner.First ? Steps.Val(1).Then<int, int>(Inner => Steps.Read(Text + Inner)) : Flow.Ok(0)")]
    [InlineData("Text is Alias.First ? Steps.Val(1).Then<int, int>(Alias => Steps.Read(Text + Alias)) : Flow.Ok(0)")]
    [InlineData("Any is not Names ? Flow.Ok(0) : Steps.Val(1).Then<int, int>(Names => Steps.Read($\"{Any}{Names}\"))")]
    [InlineData("Text is nameof(Names) ? Steps.Val(1).Then<int, int>(Names => Steps.Read(Text + Names)) : Flow.Ok(0)")]
    [InlineData(
        "$\"{Text is (Names.First)}\" == Text ? Steps.Val(1).Then<int, int>(Names => Steps.Read(Text + Names)) : Flow.Ok(0)")]
    [InlineData(
        "Text is Fixed ? Steps.Val(1).Then<int, int>(Fixed => Fixed > 0 ? Steps.Read(Text) : Flow.Ok(1)) : Flow.Ok(0)")]
    [InlineData(
        "Text is Names.First ? Steps.Val(1).Then<int, int>(Names => Names > 0 ? Steps.Read(Text) : Flow.Ok(1)) : Flow.Ok(0)")]
    [InlineData(
        "Text is Fixed ? Steps.Val(1).Then<int, int>(Fixed => Text is not null && Fixed > 0 ? Steps.Read(Text) : Flow.Ok(1)) : Flow.Ok(0)")]
    [InlineData(
        "Text is Names.First ? Steps.Val(1).Then<int, int>(Names => Text is not null && Names > 0 ? Steps.Read(Text) : Flow.Ok(1)) : Flow.Ok(0)")]
    [InlineData(
        "Steps.Val(Level.Low).Then<Level, int>(Level => Any is Level.Low ? Steps.Read($\"{Any}{Level}\") : Flow.Ok(0))")]
    public void Generate_Should_KeepTheConstant_When_AVariableOfTheCopyHasItsName(string body) => AssertValid(body);

    [Theory]
    [InlineData("Steps.Val(1).Map(m => { var NAME = 3; return NAME + Text.Length; })")]
    [InlineData("Steps.Val(1).Map(m => { const int NAME = 3; return NAME + Text.Length; })")]
    [InlineData("Steps.Val(1).Map(m => { int NAME(int n) => n; return NAME(3) + Text.Length; })")]
    [InlineData("Steps.Val(1).Map(m => { foreach (var NAME in Text) { m += NAME + Text.Length; } return m; })")]
    [InlineData("Steps.Val(1).Map(m => { if (Any is string NAME) { m += NAME.Length; } return m + Text.Length; })")]
    [InlineData("Steps.Val<int>(Any switch { string NAME => NAME.Length + Text.Length, _ => 0 })")]
    [InlineData("Steps.Val<int>((from NAME in new[] { 1 } select NAME + Text.Length).Sum())")]
    [InlineData("Flow.Ok<System.Func<int, int>>(NAME => NAME + Text.Length).Map(call => call(2))")]
    public void Generate_Should_StateTheConditionAsAuthored_When_ALocalOfTheCopyHasTheNameOfTheConstant(string branch)
    {
        foreach (var (pattern, name) in new[] { ("Alias.First", "Alias"), ("Fixed", "Fixed") })
        {
            var body = $"Text is {pattern} ? {branch.Replace("NAME", name)} : Flow.Ok(0)";
            AssertValid(body);
            AssertStates($"Text is {pattern}", body);
        }
    }

    [Theory]
    [InlineData("Steps.Val(1).Map(m => (Any is string NAME ? NAME.Length : 0) + Text.Length)")]
    [InlineData("Steps.Val(1).Map(m => (int.TryParse(Text, out var NAME) ? NAME : 0) + Text.Length)")]
    public void Generate_Should_KeepTheConstant_When_ALocalOfTheWholeCopyHasItsName(string branch)
    {
        AssertValid($"Text is Fixed ? {branch.Replace("NAME", "Fixed")} : Flow.Ok(0)");
        AssertValid($"Text is Names.First ? {branch.Replace("NAME", "Names")} : Flow.Ok(0)");
    }

    [Theory]
    [InlineData("Alias.First", "Alias")]
    [InlineData("Fixed", "Fixed")]
    public void Generate_Should_StateTheConditionAsAuthored_When_AnOuterQueryDeclaresTheNameOfTheConstant(
        string pattern,
        string name)
    {
        var body =
            $"(from {name} in new[] {{ 1 }} where {name} > 0 && Text != null select {name}).Any() ? "
            + $"Text is {pattern} ? Text.Length > 0 && Limit == Text.Length ? Steps.Read(Text) : Flow.Ok(2) : Flow.Ok(1) : Flow.Ok(0)";
        AssertValid(body);
        AssertStates($"(Text is {pattern})", body);
    }

    [Theory]
    [InlineData("Node.Next is { } x ? false ? Steps.Read(x.Name) : Flow.Ok(1) : Flow.Ok(0)")]
    [InlineData("Node.Next is { } x ? true ? Flow.Ok(1) : Steps.Read(x.Name) : Flow.Ok(0)")]
    [InlineData("Node.Next is { } @if ? false ? Steps.Read(@if.Name) : Flow.Ok(1) : Flow.Ok(0)")]
    [InlineData("false ? Node.Next is { } x ? Steps.Read(x.Name) : Flow.Ok(2) : Flow.Ok(1)")]
    [InlineData("false ? Steps.Read(Text) : Flow.Ok(1)")]
    [InlineData("Limit == 4 ? Steps.Read(Text) : Flow.Ok(1)")]
    [InlineData("false ? Steps.Val(1).Then<int, int>(n => Steps.Read(Text)) : Flow.Ok(1)")]
    [InlineData("false ? Steps.Val(1).Map(n => n + Text.Length) : Flow.Ok(1)")]
    [InlineData("false ? Steps.Val(1).Map(n => { var length = Text.Length; return n + length; }) : Flow.Ok(1)")]
    [InlineData(
        "Node.Next is { } x ? false ? Steps.Val(1).Map(n => { return n + x.Name.Length; }) : Flow.Ok(1) : Flow.Ok(0)")]
    [InlineData("Text is { } v ? Flow.Ok(0) : false ? Steps.Read(v) : Flow.Ok(1)")]
    [InlineData(
        "Steps.Bad().OrElse(e => e switch { Oops => Text is { } v ? Flow.Ok(0) : false ? Steps.Read(v) : Flow.Ok(1), _ => Flow.Ok(2) })")]
    [InlineData(
        "Limit switch { 3 => Text is { } v ? Flow.Ok(0) : false ? Steps.Read(v) : Flow.Ok(1), _ => Flow.Ok(4) }")]
    // The copy names a member where the condition that declares the variable cannot be stated.
    [InlineData(
        "Node.Next is { } Fixed && Text is Alias.First ? Steps.Val(1).Then<int, int>(Alias => false ? Steps.Read(nameof(Fixed) + Alias) : Flow.Ok(1)) : Flow.Ok(0)")]
    public void Generate_Should_CompileTheCopy_When_ItNeverRuns(string body) => AssertValid(body);

    [Theory]
    [InlineData("new { A = 1 } is var v ? Steps.Read(nameof(v)) : Flow.Ok(0)")]
    [InlineData("new { A = 1 } is var v ? Steps.Val<int>(false ? v.A : 5) : Flow.Ok(0)")]
    [InlineData("Text is { } v ? Steps.Read(nameof(v)) : Flow.Ok(0)")]
    [InlineData("int.TryParse(Text, out var number) ? Steps.Read(nameof(number)) : Flow.Ok(0)")]
    public void Generate_Should_DeclareTheVariable_When_TheCopyOnlyNamesIt(string body) => AssertValid(body);

    [Theory]
    [InlineData(
        "Steps.Give(1).Then<string?, int>(s => Steps.Val(2).Then<int, int>(n => (s ?? Text) switch { { } s when s.Length > n => Flow.Ok(1), _ => Flow.Ok(0) }))",
        "s")]
    [InlineData(
        "Steps.Give(1).Then<string?, int>(s => Steps.Val(2).Then<int, int>(n => (s switch { { } s => s.Length, _ => 0 }) > n ? Steps.Val(1) : Flow.Ok(0)))",
        "s")]
    [InlineData(
        "Steps.Give(1).Then<string?, int>(s => Steps.Val(2).Then<int, int>(n => Steps.Val<int>(s switch { { } s => s.Length + n, _ => 0 })))",
        "s")]
    [InlineData(
        "Steps.Give(1).Then<string?, int>(@if => Steps.Val(2).Then<int, int>(n => Steps.Val<int>(@if switch { { } @if => @if.Length + n, _ => 0 })))",
        "if")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val(2).Then<int, int>(n => Steps.Val<int>((from s in new[] { s } select s + n).Sum())))",
        "s")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Val<int>((from a in new[] { s } join s in new[] { 1 } on a equals s select s + n).Sum())))",
        "s")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Wrap(Steps.Val<int>(s), (Any switch { string s => s.Length, _ => n }))))",
        "s")]
    public void Generate_Should_ReportTheLocal_When_ACopyReadsAnOuterVariableOfItsName(string body, string name)
    {
        // arrange
        var test = CreateTest(body, "enable");

        // act
        var run = test.Run();
        var problem = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);

        // assert
        var text = test.Compilation.SyntaxTrees.Single().ToString();
        var site = problem.Location.SourceSpan;
        Assert.Equal("FOAM201", problem.Id);
        Assert.Contains(
            $"The expression reads the outer variable '{name}' and declares a local variable '{name}'.",
            problem.GetMessage());
        Assert.Contains($"Rename the local variable '{name}'.", problem.GetMessage());
        Assert.Equal(name, text.Substring(site.Start, site.Length).TrimStart('@'));
        Assert.True(site.Start > text.IndexOf("n =>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(
        "Steps.Give(1).Then<string?, int>(s => Steps.Val(2).Then<int, int>(n => (s ?? Text) switch { { Length: 1 } => Text is { } s ? Steps.Read(s) : Flow.Ok(1), _ => Flow.Ok(0) }))")]
    [InlineData("Steps.Val(1).Then<int, int>(s => Steps.Val<int>(new[] { 1 }.Select(s => s).Sum() + s))")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Val<int>(new[] { 1 }.Count(i => (s switch { var s => s }) == i) + n)))")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Val<int>((from a in new[] { s } where a is var s && s > 0 select a + n).Sum())))")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Val<int>((from a in new[] { s } orderby a is var s ? s : 0 select a + n).Sum())))")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Val<int>((from a in new[] { s } join b in new[] { s } on (a is var s ? s : 0) equals b select a + n).Sum())))")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Val<int>((from a in new[] { s } join b in new[] { s } on a equals (b is var s ? s : 0) select a + n).Sum())))")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Val<int>((from a in new[] { s } from b in (a is var s ? new[] { s } : null!) select b + n).Sum())))")]
    [InlineData(
        "Steps.Val(1).Then<int, int>(s => Steps.Val<int>(2).Then<int, int>(n => Steps.Val<int>((from a in new[] { s } select (from s in new[] { 1 } select s + n).Sum()).Sum())))")]
    public void Generate_Should_Compose_When_TheDeclarationOfTheSameNameIsNotInTheMethodOfTheCopy(string body)
        => AssertValid(body);

    [Theory]
    [InlineData("Text is { } Limit ? Steps.Read(nameof(Limit)) : Flow.Ok(0)")]
    [InlineData("Any is Level Level ? Steps.Val<int>((int)Level.High) : Flow.Ok(0)")]
    public void Generate_Should_CopyOnlyTheBranch_When_TheNameHasAMeaningWithoutTheVariable(string body)
    {
        // act
        var run = CreateTest(body, "disable").Run();

        // assert
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain("__FoamAssume", ReadPlan(run));
    }

    private static void AssertStates(string condition, string body)
    {
        // act
        var plan = ReadPlan(CreateTest(body, "enable").Run());

        // assert
        Assert.Contains(
            plan.Split('\n'),
            line => line.StartsWith("__FoamAssume(", StringComparison.Ordinal) && line.Contains(condition));
    }

    private static string ReadPlan(RunResult run)
        => Assert
            .Single(
                run.Output.SyntaxTrees,
                static tree => tree.FilePath.EndsWith("Foam.PlanNodes.Report.0.g.cs", StringComparison.Ordinal))
            .ToString();

    private static void AssertValid(string body)
    {
        foreach (var nullable in new[] { "enable", "disable" })
        {
            // act
            var run = CreateTest(body, nullable).Run();
            var problems = run
                .GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
                .Where(static d => d.Severity >= DiagnosticSeverity.Warning)
                // The annotations of the test source mean nothing without nullable reference types.
                .Where(static d => d.Id != "CS8632");

            // assert
            Assert.True(!problems.Any(), $"{nullable} {body}: {string.Join(", ", problems)}");
        }
    }

    private static CompilationTest CreateTest(string body, string nullable)
        => new(
            $$"""
            #nullable {{nullable}}
            using System.Linq;
            using Foam;
            using Shop;
            using Alias = Shop.Names;
            namespace Shop
            {
                public sealed class Names { public const string First = "f"; }
                public static class Outer<T> { public static class Inner { public const string First = "i"; } }
            }
            public enum Level { Low, High }
            public sealed class Node
            {
                public Node? Next { get; set; }
                public string? Name { get; set; }
            }
            public sealed record Oops(string Message);
            [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Read(string Value) { private int Execute() => Value.Length; }
            [Step] public partial record Wrap(IStep<int> Inner, int Tag) { private IStep<int> Execute() => Inner; }
            [Step] public partial record Give(int Value) { private string? Execute() => Value > 0 ? "v" : null; }
            [Step] public partial record Bad { private Result<int> Execute() => Flow.Error(new Oops("x")); }
            [Step] public partial record Report(string? Text, Node Node, object Any)
            {
                private const string Fixed = "a";
                private const int Limit = 3;
                private IStep<int> Execute() => {{body}};
            }
            """);
}
