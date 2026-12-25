using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A copy of a branch states its condition again. The names of that statement must keep their authored meaning next to
/// the variables of the copy.
/// </summary>
public class NullFactNameTests
{
    [Theory]
    [InlineData("(from a in Items from b in new[] { b } where a == b select a + b).Any()")]
    [InlineData("(from a in Items join b in new[] { b } on a equals b select a + b).Any()")]
    [InlineData("(from a in Items join b in Items on b equals b select a + b).Any()")]
    [InlineData("(from a in Items join c in new[] { b } on a equals c into b where b.Any() select a).Any()")]
    [InlineData("(from a in Items let b = b + a where b > 0 select b).Any()")]
    [InlineData("(from a in new[] { b } select a into b where b > 0 select b).Any()")]
    [InlineData("(from b in Items where b > 0 select b).Any() && b > 0")]
    [InlineData("b > 0 && (from b in Items where b > 0 select b).Any()")]
    [InlineData("(from Size in Items where Size > 0 select Size).Count() == Size()")]
    [InlineData("(from Limit in Items where Limit > 0 select Limit).Count() < Limit")]
    public void Generate_Should_KeepTheMember_When_AQueryVariableOfTheConditionHasItsName(string condition)
    {
        string[] branches =
        [
            "Steps.Val(2).Then<int, int>(b => Steps.Val<int>(b + Items.Length))",
            "Steps.Val(2).Then<int, int>(Size => Steps.Val<int>(Size + Items.Length))",
            "Steps.Val(2).Then<int, int>(Limit => Steps.Val<int>(Limit + Items.Length))",
            "from b in Steps.Val(2) from c in Steps.Val<int>(b) select b + c + Items.Length",
            "Steps.Val(Items.Length)"
        ];
        foreach (var branch in branches)
        {
            AssertValid($"{condition} ? {branch} : Flow.Ok(0)");
            AssertValid($"!({condition}) ? Flow.Ok(0) : {branch}");
        }
    }

    [Theory]
    [InlineData("(from a in Items from b in Items where a == b select b).Any()")]
    [InlineData("(from a in Items join b in Items on a equals b select b).Any()")]
    [InlineData("(from a in Items let b = a where b > 0 select b).Any()")]
    public void Generate_Should_KeepTheMember_When_AnOuterConditionDeclaresItsName(string outer)
    {
        AssertValid(
            $"{outer} ? b > 0 && Items.Length > 0 ? "
                + "Steps.Val(2).Then<int, int>(b => Steps.Val<int>(b + Items.Length)) : Flow.Ok(0) : Flow.Ok(1)");
        AssertValid(
            $"!{outer} ? Flow.Ok(1) : (from a in Items from b in new[] {{ b }} where a == b select b).Any() ? "
                + "Steps.Val(2).Then<int, int>(b => Steps.Val<int>(b + Items.Length)) : Flow.Ok(0)");
    }

    [Theory]
    [InlineData("(from b in Items where b > 0 select b).Any()")]
    [InlineData("(from a in Items let b = a where b > 0 select b).Any()")]
    [InlineData("(from a in Items where a is var b && b > 0 select a).Any()")]
    public void Generate_Should_LeaveTheMemberUnqualified_When_OnlyAnOuterQueryDeclaresItsName(string outer)
    {
        // arrange
        var body = $"{outer} ? b > 0 && Items.Length > 0 ? Steps.Val(Items.Length) : Flow.Ok(1) : Flow.Ok(0)";
        AssertValid(body);

        // act
        var run = CreateTest(body).Run();

        // assert
        Assert.DoesNotContain(run.Output.SyntaxTrees, static tree => tree.ToString().Contains("this.b"));
    }

    [Theory]
    [InlineData("Steps.Val(3).Then<int, int>(s => BODY)")]
    [InlineData("Limit is var s ? BODY : Flow.Ok(0)")]
    public void Generate_Should_DeclareAVariableOnce_When_SeveralConditionsReadIt(string composition)
    {
        // arrange
        var body = composition.Replace(
            "BODY",
            "s > 0 && s < 9 && Items.Length > 0 ? s > 1 && Items.Length > 1 ? Steps.Val(Items.Length) : Flow.Ok(2) : Flow.Ok(1)");
        AssertValid(body);

        // act
        var run = CreateTest(body).Run();

        // assert
        const string statement = "(s > 0 && s < 9 && Items.Length > 0) && (s > 1 && Items.Length > 1)";
        Assert.Contains(run.Output.SyntaxTrees, static tree => tree.ToString().Contains(statement));
    }

    [Theory]
    [InlineData("(from a in Items where a is var s && s > 0 select a).Any() && s > 1")]
    [InlineData("s > 1 && (from a in Items where a is var s && s > 0 select a).Any()")]
    [InlineData("(from a in Items let t = a switch { var s => s } select t).Sum() + s > 1")]
    [InlineData("(from a in Items where a > 0 select a is var s ? s : 0).Sum() > 1 && s > 1")]
    [InlineData("Items.Any(a => a is var s && s > 0) && s > 1")]
    public void Generate_Should_KeepTheOuterVariable_When_AQueryOfTheConditionDeclaresItsName(string condition)
    {
        foreach (var branch in new[] { "Steps.Val<int>(s)", "Steps.Val<int>(Items.Length)" })
        {
            AssertValid($"Steps.Val(3).Then<int, int>(s => {condition} ? {branch} : Flow.Ok(0))");
            AssertValid($"Steps.Val(3).Then<int, int>(s => !({condition}) ? Flow.Ok(0) : {branch})");
            AssertValid($"Limit is var s ? {condition} ? {branch} : Flow.Ok(1) : Flow.Ok(0)");
        }
    }

    [Theory]
    [InlineData("s > 1 && Items.Length > 0 ? Steps.Val<int>(Items.Length) : Flow.Ok(1)")]
    [InlineData("s > 1 && Items.Length > 0 ? Steps.Val<int>(s + Items.Length) : Flow.Ok(1)")]
    [InlineData(
        "Steps.Val(2).Then<int, int>(n => s > n && Items.Length > 0 ? Steps.Val<int>(Items.Length) : Flow.Ok(1))")]
    public void Generate_Should_KeepTheOuterVariable_When_AQueryOfAnOuterConditionDeclaresItsName(string branch)
        => AssertValid(
            "Steps.Val(3).Then<int, int>(s => "
                + $"(from a in Items where a is var s && s > 0 select a).Any() ? {branch} : Flow.Ok(0))");

    private static void AssertValid(string body)
    {
        // act
        var run = CreateTest(body).Run();
        var problems = run
            .GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(static d => d.Severity >= DiagnosticSeverity.Warning);

        // assert
        Assert.True(!problems.Any(), $"{body}: {string.Join(", ", problems)}");
    }

    private static CompilationTest CreateTest(string body)
        => new(
            $$"""
            #nullable enable
            using System.Linq;
            using Foam;
            [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Report(int[] Items)
            {
                private const int Limit = 3;
                private int b => 1;
                private static int Size() => 2;
                private IStep<int> Execute() => {{body}};
            }
            """);
}
