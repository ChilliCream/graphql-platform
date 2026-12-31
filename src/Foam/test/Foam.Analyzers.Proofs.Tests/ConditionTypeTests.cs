using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# also accepts a condition that is not a bool, when an <c>operator true</c> decides it. The operator can be an
/// extension, and a step can select an overload that gives such a type only once it has its interface.
/// </summary>
public sealed class ConditionTypeTests
{
    private const string Steps = """
        using System;
        using Foam;
        using static Foam.Flow;

        namespace Stock;

        public readonly record struct Sign(int Value)
        {
            public static bool operator true(Sign sign) => sign.Value > 1;
            public static bool operator false(Sign sign) => sign.Value <= 1;
        }
        // Its 'true' is the opposite of the bool, and it takes over '&&' and '||'.
        public readonly record struct Inverted(bool Value)
        {
            public static implicit operator Inverted(bool value) => new(value);
            public static bool operator true(Inverted value) => !value.Value;
            public static bool operator false(Inverted value) => value.Value;
            public static bool operator !(Inverted value) => value.Value;
            public static Inverted operator &(Inverted left, Inverted right) => new(left.Value && right.Value);
            public static Inverted operator |(Inverted left, Inverted right) => new(left.Value || right.Value);
        }
        public readonly record struct Plain(int Value)
        {
            public static implicit operator Plain(bool value) => new(value ? 3 : 0);
        }
        public static class PlainOperators
        {
            extension(Plain)
            {
                public static bool operator true(Plain value) => value.Value > 1;
                public static bool operator false(Plain value) => value.Value <= 1;
                public static Plain operator &(Plain left, Plain right) => new(Math.Min(left.Value, right.Value));
            }
        }
        // The conversion wins over the operator.
        public readonly record struct Both(bool Value)
        {
            public static implicit operator bool(Both both) => both.Value;
            public static bool operator true(Both both) => !both.Value;
            public static bool operator false(Both both) => both.Value;
        }
        public static class Pick
        {
            public static bool Kind(object value) => false;
            public static Inverted Kind<T>(IStep<T> value) => new(false);
            public static bool Judge(this object value) => false;
            public static Sign Judge<T>(this IStep<T> value) => new(3);
            public static bool IsStep<T>(IStep<T> value) => true;
            public static Plain Find(int id, out string text) { text = "t" + id; return new(id); }
        }
        public sealed record Missing(int Id);

        public static partial class S
        {
            [Step] public partial record Num(int Id) { private int Execute() => Id; }
            [Step] public partial record Text(string Value) { private string Execute() => Value + Value.Length; }
            [Step] public partial record Show(int Id) { private string Execute() => "s" + Id; }
            [Step] public partial record Fail(int Id) { private Result<string> Execute() => Error(new Missing(Id)); }
            [Step] public partial record GetPlain(int Id) { private Plain Execute() => new(Id); }
            [Step] public partial record GetBoth(int Id) { private Both Execute() => new(Id > 1); }
            [Step] public partial record GetBool(int Id) { private bool Execute() => Id > 1; }
        }
        """;

    private const string Composition = """
        using Foam;
        using Stock;
        using static Foam.Flow;
        using static Stock.SExtensions;

        namespace App;

        [Step] public partial record Caller(int Id)
        {
            private string? Name => Id > 1 ? "ab" : null;
            private bool? Maybe => Id > 1;
            private IStep<string> Execute() => {BODY};
        }
        """;

    public static MatrixTheoryData<string, bool> TestedConditions
        => new(
            [
                // The operator is an extension.
                "new Plain(Id) ? Show(1) : Show(2)",
                "GetPlain(Id).Then(p => p ? Show(1) : Show(2))",
                "Id > 1 && new Plain(Id) ? Show(1) : Show(2)",
                "GetBool(Id).Then(a => a && new Plain(Id) ? Show(1) : Show(2))",
                "from p in GetPlain(Id) from r in p ? Show(1) : Show(2) select r",
                "Fail(Id).OrElse(e => new Plain(Id) ? Show(1) : Show(2))",
                "(new Plain(Id) ? Num(1) : Num(2)).Then(x => Show(x))",
                "new Plain(Id) ? new Plain(Id - 1) ? Show(1) : Show(2) : Show(3)",
                // The step selects the overload.
                "Pick.Kind(new S.Num(Id)) ? Show(1) : Show(2)",
                "Pick.Kind(Num(Id)) ? Show(1) : Show(2)",
                "GetBool(Id).Then(a => a && Pick.Kind(new S.Num(Id)) ? Show(1) : Show(2))",
                "GetBool(Id).Then(a => a && Pick.Kind(Num(Id)) ? Show(1) : Show(2))",
                "GetBool(Id).Then(a => Pick.Kind(new S.Num(Id)) || a ? Show(1) : Show(2))",
                "new S.Num(Id).Judge() ? Show(1) : Show(2)",
                "GetBool(Id).Then(a => new S.Num(Id).Judge() ? Show(a ? 1 : 3) : Show(2))"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(TestedConditions))]
    public async Task Run_Should_DecideAsCSharp_When_TheConditionIsNotABool(string body, bool isReferenced)
    {
        // act
        var (run, library) = StepPlacement.Run(Steps, Compose(body), isReferenced);

        // assert
        run.AssertValid();
        Assert.Contains("? true : false", run.GetSource("Foam.PlanNodes.App.Caller.0"), StringComparison.Ordinal);
        foreach (var id in new[] { 0, 2, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", id);
        }
    }

    // The branch reads a variable that the condition declares or proves not to be null, so its copy states the condition.
    public static MatrixTheoryData<string, bool> ProvingConditions
        => new(
            [
                "Pick.Find(Id, out var text) ? Text(text) : Show(2)",
                "Name != null && new S.Num(Id) == new S.Num(2) ? Text(Name) : Show(2)",
                "Name switch { { } name when new Plain(Id) => Text(name), _ => Show(2) }"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(ProvingConditions))]
    public Task Run_Should_KeepWhatTheConditionProves_When_ItIsNotKnownToBeABool(string body, bool isReferenced)
        => StepPlacement.AssertSameAsync<string>(Steps, Compose(body), isReferenced, "App.Caller", 0, 2, 5);

    public static MatrixTheoryData<string, bool> CopiedConditions
        => new(
            [
                "Id > 1 ? Show(1) : Show(2)",
                "GetBool(Id).Then(a => a && Id > 3 ? Show(1) : Show(2))",
                "GetBool(Id).Then(a => !a ? Show(1) : Show(2))",
                "GetPlain(Id).Then(p => p.Value > 1 ? Show(1) : Show(2))",
                "GetPlain(Id).Then(p => p.Value.Equals(2) ? Show(1) : Show(2))",
                "GetBoth(Id).Then(q => q ? Show(1) : Show(2))",
                "new Both(Id > 1) ? Show(1) : Show(2)",
                "Pick.IsStep(new S.Num(Id)) ? Show(1) : Show(2)"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(CopiedConditions))]
    public async Task Generate_Should_CopyTheCondition_When_ItsTypeIsKnownToConvertToBool(
        string body,
        bool isReferenced)
    {
        // act
        var (run, library) = StepPlacement.Run(Steps, Compose(body), isReferenced);

        // assert
        run.AssertValid();
        var plan = run.GetSource("Foam.PlanNodes.App.Caller.0");
        Assert.DoesNotContain("? true : false", plan, StringComparison.Ordinal);
        foreach (var id in new[] { 0, 2, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", id);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_LeaveTheErrorToCSharp_When_TheConditionIsNullable(bool isReferenced)
    {
        // act
        var (run, _) = StepPlacement.Run(Steps, Compose("Maybe ? Show(1) : Show(2)"), isReferenced);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var error = Assert.Single(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error
                && run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
        Assert.Equal("CS0266", error.Id);
    }

    private static string Compose(string body) => Composition.Replace("{BODY}", body);
}
