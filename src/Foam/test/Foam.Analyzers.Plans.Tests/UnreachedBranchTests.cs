using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# checks neither assignments nor null values in a branch that it never reaches, also where the condition is not a
/// constant. The copy of such a branch has to build as well. A name without a meaning in the copy and a variable of a
/// type without a name are reported.
/// </summary>
public sealed class UnreachedBranchTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;

        namespace Stock;

        public static class Pick
        {
            public static bool Find(int id, out string text) { text = "t" + id; return id > 1; }
            public static bool Keep<T>(T value, out T kept) { kept = value; return true; }
        }

        public static partial class S
        {
            [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Num(int Id) { private string Execute() => "n" + Id; }
            [Step] public partial record Text(string Value) { private string Execute() => Value + Value.Length; }
            [Step] public partial record Label(string Name, object? Value) { private string Execute() => Name + Value; }
            [Step] public partial record Wrap(string Before, IStep<string> Child, string After)
            {
                private IStep<string> Execute() => Child.Map(value => Before + value + After);
            }
        }
        """;

    // The warning says that a pattern never matches, which is what these rows are about.
    private const string Composition = """
        #pragma warning disable CS8519
        using Foam;
        using Stock;
        using static Foam.Flow;
        using static Stock.SExtensions;

        namespace App;

        [Step] public partial record Caller(int Id)
        {
            private const int Limit = 3;
            private const bool Off = false;
            private string? Name => Id > 1 ? "ab" : null;
            private object Any => Id;
            private IStep<string> Execute() => {BODY};
        }
        """;

    public static MatrixTheoryData<string, bool> UnreachedBranches
        => new(
            [
                // A value that may be null.
                "Id > 0 && false ? Text(Name) : Num(1)",
                "true || Id > 0 ? Num(1) : Text(Name)",
                "Limit is 8 ? Text(Name) : Num(1)",
                "Any is var v ? Num(1) : Text(Name)",
                "Pick.Find(Id, out var v) ? true || Id > 0 ? Num(1) : Text(Name) : Num(v.Length)",
                "Val<int>(Id).Then<int, string>(x => x is var y ? Num(y) : Text(Name))",
                "Id switch { 5 when Id > 0 && false => Text(Name), _ => Num(1) }",
                "Id switch { var n when n > 1 || true => Num(n), _ => Text(Name) }",
                "Limit switch { 8 => Text(Name), _ => Num(1) }",
                // A variable that is not assigned there.
                "Name is { } v ? Num(0) : Id > 0 && false ? Text(v) : Num(1)",
                "Name is { } v ? Num(0) : Limit is 8 ? Text(v) : Num(1)",
                "Name is { } v ? Num(0) : Num(1).Map(n => Id > 0 && false ? v : n)",
                "Name is { } v ? Num(0) : Wrap(nameof(v), Num(1), Id > 0 && false ? v : \"x\")",
                "Name is { } v ? Num(0) : Val<int>(Id).Then<int, string>(x => x > 0 && false ? Text(v) : Num(x))",
                "Name is { } v ? Num(0) : Num(Id > 0 && false && v.Length > 1 ? 1 : 2)",
                "(Name is { } v ? Num(0) : Num(1)).Map(n => Id > 0 && false ? v : n)",
                "Id > 1 || Pick.Find(Id, out var v) ? Num(1) : Id > 0 && false ? Text(v) : Num(2)",
                "Id switch { > 1 when Name is { } v || Id > 2 => Id > 0 && false ? Text(v) : Num(1), _ => Num(2) }",
                // The branch has parentheses or a cast around its operation.
                "Name is { } v ? Num(0) : (Id > 0 && false ? Text(v) : Num(1))",
                "Name is { } v ? Num(0) : (((Id > 0 && false ? (Text(v)) : (Num(1)))))",
                "Name is not { } v ? (Id > 0 && false ? Text(v) : Num(1)) : Text(v)",
                "Name is { } v ? Num(0) : (Id > 1 ? (Id > 0 && false ? Text(v) : Num(1)) : (Num(2)))",
                "Name is { } v ? Num(0) : (IStep<string>)(Id > 0 && false ? Text(v) : Num(1))",
                "Id switch { > 1 when Name is { } v || Id > 2 => (Id > 0 && false ? Text(v) : Num(1)), _ => Num(2) }",
                "Id > 1 && Name is { } v ? Text(v) : (Id > 0 && false ? Text(v) : Num(1))",
                "Id > 1 || Pick.Find(Id, out var v) ? (Id > 0 && false ? Text(v) : Num(2)) : Text(v)",
                "Name is { } v ? Num(0) : (from x in Num(1) select Id > 0 && false ? v : x)",
                "(Name is { } v ? Num(0) : (Num(1))).Map(n => Id > 0 && false ? v : n)"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(UnreachedBranches))]
    public Task Run_Should_GiveTheValueOfCSharp_When_ABranchIsNeverReached(string body, bool isReferenced)
        => StepPlacement.AssertSameAsync<string>(Steps, Compose(body), isReferenced, "App.Caller", 0, 2, 5);

    // A branch that is reached must take the value of the variable, however its condition is written.
    public static MatrixTheoryData<string, bool> ReachedBranches
        => new(
            [
                "Name is { } v || Limit is 8 ? Text(v) : Num(1)",
                "Name is { } v && (Id > 9 || true) ? Text(v) : Num(1)",
                "!(Name is { } v) ? Num(1) : Text(v)",
                "Pick.Find(Id, out var v) || Id > 3 ? Text(v) : Text(v + \"!\")",
                "Val<int>(Id).Then<int, string>(x => Pick.Find(x, out var v) && x > 3 ? Text(v) : Text(v + \"!\"))",
                "Val<string>(\"a\" + Id).Then<string, string>(x => x.Length > 1 && x is { } v ? Text(v) : Num(1))"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(ReachedBranches))]
    public Task Run_Should_TakeTheValueOfTheVariable_When_TheBranchIsReached(string body, bool isReferenced)
        => StepPlacement.AssertSameAsync<string>(Steps, Compose(body), isReferenced, "App.Caller", 0, 2, 5);

    public static MatrixTheoryData<string, bool> NamedVariables
        => new(
            [
                "Name is { } v ? Name is not nameof(v) ? Text(Name) : Num(2) : Num(3)",
                "Name is { } v ? Num(0) : Name is not nameof(v) ? Num(1) : Num(2)",
                "Val<int>(Id).Then<int, string>(v => Name is nameof(v) ? Text(Name) : Num(1))",
                "Val<int>(Id).Then<int, string>(v => Name is null or nameof(v) ? Num(v) : Text(Name))",
                "Label(Pick.Find(Id, out var v) ? \"a\" : \"b\", nameof(v))"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(NamedVariables))]
    public Task Run_Should_GiveTheValueOfCSharp_When_ANameOfNamesAVariable(string body, bool isReferenced)
        => StepPlacement.AssertSameAsync<string>(Steps, Compose(body), isReferenced, "App.Caller", 0, 2, 5);

    // Another argument of the wrapper declares the variable, and each argument is copied on its own.
    public static MatrixTheoryData<string, bool> UndeclaredNames
        => new(["nameof(v)", "Off ? v : \"x\""], [false, true]);

    [Theory]
    [MemberData(nameof(UndeclaredNames))]
    public void Generate_Should_RejectTheName_When_TheCopyDoesNotDeclareIt(string argument, bool isReferenced)
        => AssertRejected(
            $"Wrap(Pick.Find(Id, out var v) ? \"a\" : \"b\", Num(1), {argument})",
            isReferenced,
            "FOAM201",
            "'App.Caller' cannot compose the expression that reads 'v'. 'v' is declared outside that expression, and "
                + "generated code cannot carry its value there. Declare 'v' in the expression that reads it, or pass "
                + "the value on with 'let', 'Then' or a pattern of the condition. See "
                + "https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam "
                + "package.");

    // The advice of the message above.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Run_Should_GiveTheValueOfCSharp_When_TheValueIsPassedOn(bool isReferenced)
        => StepPlacement.AssertSameAsync<string>(
            Steps,
            Compose("Ok(\"t\" + Id).Then(v => Wrap(Id > 1 ? \"a\" : \"b\", Num(1), nameof(v) + v))"),
            isReferenced,
            "App.Caller",
            0,
            2,
            5);

    public static MatrixTheoryData<string, bool> AnonymousVariables
        => new(
            [
                "new { A = Id } is var v ? Num(v.A) : Num(0)",
                "new { A = Id } is { A: > 1 } v ? Num(v.A) : Num(0)",
                "new[] { new { A = Id } } is [var v] ? Num(v.A) : Num(0)",
                "(new { A = Id }, 1) is (var v, _) ? Num(v.A) : Num(0)",
                "new { A = Id } switch { { A: > 1 } v => Num(v.A), _ => Num(0) }",
                "Pick.Keep(new { A = Id }, out var v) ? Num(v.A) : Num(0)",
                "Val<int>(Id).Then(x => new { A = x } is var v ? Num(v.A) : Num(0))"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(AnonymousVariables))]
    public void Generate_Should_RejectTheVariable_When_ABranchReadsAnAnonymousType(string body, bool isReferenced)
        => AssertRejected(
            body,
            isReferenced,
            "FOAM222",
            "Generated code cannot name the anonymous type used in 'App.Caller'. Use a named type or tuple for the "
                + "computed value. See https://chillicream.com/docs/foam/diagnostics/foam222 or "
                + "docs/diagnostics/foam222.md in the Foam package.");

    public static MatrixTheoryData<string, bool> AnonymousConditions
        => new(
            [
                // No branch reads the variable.
                "new { A = Id } is var v && v.A > 1 ? Num(1) : Num(0)",
                // The advice of the message.
                "(A: Id, B: 1) is var v ? Num(v.A) : Num(0)"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(AnonymousConditions))]
    public Task Run_Should_GiveTheValueOfCSharp_When_NoBranchTakesAnAnonymousType(string body, bool isReferenced)
        => StepPlacement.AssertSameAsync<string>(Steps, Compose(body), isReferenced, "App.Caller", 0, 2, 5);

    private static void AssertRejected(string body, bool isReferenced, string id, string message)
    {
        // act
        var (run, _) = StepPlacement.Run(Steps, Compose(body), isReferenced);

        // assert
        var token = TestContext.Current.CancellationToken;
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(id, error.Id);
        Assert.Equal("v", error.Location.SourceTree!.GetText(token).ToString(error.Location.SourceSpan));
        Assert.Equal(message, error.GetMessage());
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(token),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    private static string Compose(string body) => Composition.Replace("{BODY}", body);
}
