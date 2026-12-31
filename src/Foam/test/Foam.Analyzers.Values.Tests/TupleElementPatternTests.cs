using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# matches the elements of a tuple literal in place, so a pattern on an element can run a member on the variable
/// itself. A dotted property name reaches the member without a nested pattern.
/// </summary>
public class TupleElementPatternTests
{
    [Theory]
    [InlineData("(D, 1) is { Item1.Value: int }", "Case")]
    [InlineData("(D, 1) is { Item1.Value: > 5 }", "Case")]
    [InlineData("(D, 1) is not { Item1.Value: not int }", "Case")]
    [InlineData("(1, D) is { Item2.Value: int }", "Case")]
    [InlineData("(Own: D, 1) is { Own.Value: int }", "Case")]
    [InlineData("(Own: D, 1) is { Item1.Value: int }", "Case")]
    [InlineData("(D!, 1) is { Item2: 1, Item1.Value: int }", "Case")]
    [InlineData("(D, 1) is (_, 1) { Item1.Value: int }", "Case")]
    [InlineData("(D, 1) switch { { Item1.Value: int } => true, _ => false }", "Case")]
    [InlineData("(D, 1) is { Item1.Up: 1 }", "Mark")]
    [InlineData("(D, 1) is { Item1.Label.Length: 1 }", "Mark")]
    [InlineData("(D, 1) switch { { Item1.Up: 1 } => true, _ => false }", "Mark")]
    // C# matches these on a copy of the literal. Foam does not tell them apart and rejects them too.
    [InlineData("(D, 1) switch { { Item1.Value: int } when D.Id >= 0 => true, _ => false }", "Case")]
    [InlineData("(D, 1) switch { { Item1.Value: int } => true, _ when D.Id > 5 => true, _ => false }", "Case")]
    [InlineData("(D, 1) switch { { Item1.Value: int } => true, var pair => pair.Item2 > 1 }", "Case")]
    [InlineData("(D, 2, 3, 4, 5, 6, 7, 8) is { Item1.Value: int }", "Case")]
    public void Generate_Should_RejectTheWrite_When_ADottedNameReachesTheMember(string use, string type)
    {
        foreach (var source in Sources(type))
        {
            Reject($"{source}.Then(D => Ok(0).Map(x => {use} ? 1 : 0).Map(y => y + D.Id))", type, "FOAM201");
            Reject(ComposeAroundCheck(source, use), type, "FOAM401");
        }
    }

    [Theory]
    [InlineData("case { Item1.Value: int }:")]
    [InlineData("case { Item1.Value: int } when x >= 0:")]
    public void Generate_Should_RejectTheWrite_When_ADottedNameIsInACaseLabel(string label)
    {
        foreach (var source in Sources("Case"))
        {
            var use = $"{{ switch ((D, 1)) {{ {label} return 1; default: return 0; }} }}";
            Reject($"{source}.Then(D => Ok(0).Map(x => {use}).Map(y => y + D.Id))", "Case", "FOAM201");
        }
    }

    [Theory]
    [InlineData("(D, 1) is { Item1.Id: 0 }", "Case")]
    [InlineData("(D, 1) is { Item1.Value: not null }", "Case")]
    [InlineData("(D, 1) is { Item1.Value: string }", "Case")]
    [InlineData("(D, 1) is { Item1.Id: 0 }", "Mark")]
    // The dotted name reads another element.
    [InlineData("(new Case(4), D) is { Item1.Value: int }", "Case")]
    [InlineData("(Own: new Case(4), D) is { Own.Value: int }", "Case")]
    [InlineData("(new Mark(), D) is { Item1.Up: 1 }", "Mark")]
    // A member of the variable and an element of a nested tuple are copies.
    [InlineData("(D, 1) is { Item1.Case.Value: int }", "Holder")]
    [InlineData("((D, 1), 2) is { Item1.Item1.Value: int }", "Case")]
    public void Generate_Should_AcceptTheUse_When_ADottedNameOnlyReadsTheVariable(string use, string type)
    {
        foreach (var source in Sources(type))
        {
            Accept($"{source}.Then(D => Ok(0).Map(x => {use} ? 1 : 0).Map(y => y + D.Id))", type);
            Accept(ComposeAroundCheck(source, use), type);
        }
    }

    private static void Reject(string body, string type, string id)
    {
        // arrange
        var test = Compose(body, type);

        // act
        var run = test.Run();

        // assert
        var errors = run.GeneratorDiagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(errors.Select(static d => d.Id).SequenceEqual([id]), $"{body}: {string.Join(", ", errors)}");
    }

    private static void Accept(string body, string type)
    {
        // arrange
        var test = Compose(body, type);

        // act
        var run = test.Run();

        // assert
        Assert.True(run.GeneratorDiagnostics.IsEmpty, $"{body}: {string.Join(", ", run.GeneratorDiagnostics)}");
        run.AssertValid();
    }

    private static string[] Sources(string type) => [$"Ok(new {type}())", $"S.Echo(new {type}())"];

    // The step after the condition needs the check of the value that the condition changes.
    private static string ComposeAroundCheck(string source, string condition)
        => $"{source}.Then(own => S.Vet(own).Then(_ => "
        + $"(own is var D && ({condition}) ? Ok(1) : Ok(0)).Then(x => S.Release(D))))";

    private static CompilationTest Compose(string body, string type)
        => new(
            $$"""
            using Foam;
            using static Foam.Flow;
            public sealed class Writable;
            [System.Runtime.CompilerServices.Union]
            public struct Case
            {
                public int Id;
                public Case(int id) { }
                public Case(string id) { }
                public object Value => 7;
                public bool HasValue => true;
                public bool TryGetValue(out int id) { id = 7; Id++; return true; }
                public readonly bool TryGetValue(out string id) { id = ""; return false; }
            }
            public struct Mark { public int Id; }
            public struct Holder { public int Id; public Case Case; }
            public static class MarkExtensions
            {
                extension(ref Mark mark)
                {
                    public int Up => ++mark.Id;
                    public string Label => "" + ++mark.Id;
                }
            }
            public static partial class S
            {
                [Step] public partial record Echo<T>(T Value) { private T Execute() => Value; }
                [Step] public sealed partial record Vet([Ensures<Writable>] {{type}} Value) { private static bool IsWritable([Proves<Writable>] {{type}} value) => true; private IStep<Unit> Execute() => IsWritable(Value) ? Ok() : Error("unchecked"); }
                [Step] public partial record Release([Requires<Writable>] {{type}} Value) { private int Execute() => 1; }
            }
            [Step] public partial record Report { private IStep<int> Execute() => {{body}}; }
            """);
}
