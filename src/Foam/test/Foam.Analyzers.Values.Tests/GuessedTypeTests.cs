using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The value of a step has no type in C# before the factories exist. A call on it then binds to an extension method of
/// that name, also when the value has such a method itself.
/// </summary>
public sealed class GuessedTypeTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Probe.SExtensions;

        namespace Probe;

        public sealed record Box(int Size)
        {
            public int Total() => Size;
            public Box Next() => new(Size + 1);
            public int[] Many() => [Size, 3];
            public (int First, int Second) Halves() => (Size, 1);
            public Held<int> Open() => new(Size);
            public Missing Fault() => new(Size);
            public Missing Error() => new(Size);
            public Sign Sure() => new(Size);
            public double Real() => Size;
            public int Slot = 7;
            public (int A, int B) Named() => (Size, 1);
            public bool TryTotal(out int total) { total = Size; return true; }
        }
        public sealed record Held<T>(T Value) : IDisposable { public void Dispose() { } }
        public sealed record Missing(int Id);
        public sealed record Other(int Id);
        public readonly record struct Wrong(int Size);
        public readonly record struct Sign(int Value)
        {
            public static bool operator true(Sign sign) => sign.Value > 0;
            public static bool operator false(Sign sign) => sign.Value <= 0;
        }
        public readonly record struct Both(bool Value)
        {
            public static implicit operator bool(Both both) => both.Value;
            public static bool operator true(Both both) => !both.Value;
            public static bool operator false(Both both) => both.Value;
        }
        public class Judge(int value)
        {
            private readonly int _value = value;
            public static bool operator true(Judge judge) => judge._value > 0;
            public static bool operator false(Judge judge) => judge._value <= 0;
        }
        public sealed class StrictJudge(int value) : Judge(value - 3);
        public static class BoxExtensions
        {
            public static double Total(this Box box) => 9;
            public static Wrong Next(this Box box) => new(1);
            public static double[] Many(this Box box) => [9];
            public static (double First, double Second) Halves(this Box box) => (9, 9);
            public static Held<double> Open(this Box box) => new(9);
            public static Other Fault(this Box box) => new(9);
            public static Other Error(this Box box) => new(9);
            public static bool TryTotal(this Box box, out double total) { total = 9; return true; }
            public static int Real(this Box box) => 9;
            public static (int X, int Y) Named(this Box box) => (9, 9);
            public static int Triple(this Box box) => box.Size * 3;
        }
        public static class Get
        {
            public static T Same<T>(T value) => value;
            public static bool Out<T>(T value, out T result) { result = value; return true; }
        }
        public static partial class S
        {
            [Step] public partial record GetBox(int Id) { private Box Execute() => new(Id); }
            [Step] public partial record GetName(int Id) { private string Execute() => "a" + Id; }
            [Step] public partial record GetSign(int Id) { private Sign Execute() => new(Id - 3); }
            [Step] public partial record GetBoth(int Id) { private Both Execute() => new(Id > 1); }
            [Step] public partial record GetJudge(int Id) { private StrictJudge Execute() => new(Id); }
            [Step] public partial record Num(int Id) { private int Execute() => Id; }
            [Step] public partial record Show(object? Value) { private string Execute() => Value + ":" + Value?.GetType().Name; }
            [Step] public partial record Keep<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Two<T>(T A, T B) { private string Execute() => A + "/" + B + ":" + typeof(T).Name; }
            [Step] public partial record Maybe<T>(T A, T? B) where T : struct
            {
                private string Execute() => A + "/" + B + ":" + typeof(T).Name;
            }
            [Step] public partial record First<T>(T[] A, T B) { private string Execute() => A[0] + "/" + B + ":" + typeof(T).Name; }
            [Step] public partial record Call<T>(Func<int, T> A, T B)
            {
                private string Execute() => A(1) + "/" + B + ":" + typeof(T).Name;
            }
            [Step] public partial record Note<T>(IStep<T> Inner, object? Data) { private IStep<T> Execute() => Inner; }
            [Step] public partial record Mark<T, U>(IStep<T> Inner, U Data) { private IStep<T> Execute() => Inner; }
            [Step] public partial record Tag<T, U>(IStep<T> Inner, U A, U B) { private IStep<T> Execute() => Inner; }
            [Step] public partial record NumD(int Id) { private double Execute() => Id; }
            [Step] public partial record Repl<T>(IStep<T> Next, T Value) { private IStep<T> Execute() => Next.Map(_ => Value); }
            [Step] public partial record Swap<T, U>(IStep<T> Next, T Value, U Data)
            {
                private IStep<T> Execute() => Next.Map(_ => Value);
            }
            [Step] public partial record Pick<T, U>(IStep<T> Next, Func<T, U> Read, U Data) { private IStep<T> Execute() => Next; }
            [Step] public partial record Check(int Id) { private Result<int> Execute() => Id > 9 ? Ok(Id) : Error(new Other(Id)); }
            [Step] public partial record ShowLater(object? Value)
            {
                private async ValueTask<string> Execute() { await Task.Yield(); return Value + ":" + Value?.GetType().Name; }
            }
        }
        [Step] public partial record Caller(int Id) { private IStep<{TYPE}> Execute() => {BODY}; }
        """;

    [Theory]
    [InlineData("GetBox(Id).Map(b => b.Total()).Then(t => Show(t / 2))")]
    [InlineData("GetBox(Id).Then(b => Ok(b.Total())).Then(t => Show(t / 2))")]
    [InlineData("from b in GetBox(Id) let t = b.Total() from r in Show(t / 2) select r")]
    [InlineData("from b in GetBox(Id) let t = b.Total() let u = t / 2 from r in Show(u) select r")]
    [InlineData("from b in GetBox(Id) let t = b.Total() from x in Num(1) let u = t from r in Show(u / 2) select r")]
    [InlineData("from b in GetBox(Id) let t = (b.Total(), 1) from r in Show(t.Item1 / 2) select r")]
    [InlineData("from b in GetBox(Id) let t = Id > 0 ? b.Total() : 1 from r in Show(t / 2) select r")]
    [InlineData("from b in GetBox(Id) let t = Id switch { > 3 => b.Total(), _ => 0 } from r in Show(t / 2) select r")]
    [InlineData("from b in GetBox(Id) let n = b.Next() let t = n.Total() from r in Show(t / 2) select r")]
    [InlineData("GetName(Id).Map(n => n.ToUpper()).Then(u => Show(u))")]
    [InlineData("from n in GetName(Id) let u = n.ToUpper() let l = u.ToLower() from r in Show(l + u) select r")]
    [InlineData("GetBox(Id).Map(b => b.Halves()).Then((x, y) => Show(x / 2 + y))")]
    [InlineData("(Id > 0 ? GetBox(Id).Map(b => b.Total()) : Num(1)).Then(t => Show(t / 2))")]
    [InlineData("(Id > 9 ? Num(1) : GetBox(Id).Map(b => b.Total())).Then(t => Show(t / 2))")]
    [InlineData("(Id switch { 1 => Num(1), _ => GetBox(Id).Map(b => b.Total()) }).Then(t => Show(t / 2))")]
    [InlineData("GetBox(Id).Then(b => Id > 9 ? Ok(b.Slot) : Ok(b.Total())).Then(t => Show(t / 2))")]
    [InlineData("WhenAll(GetBox(Id).Map(b => b.Total()), Num(1)).Then((t, u) => Show(t / 2))")]
    [InlineData("GetBox(Id).Map(b => b.Total()).Finally(Ok()).Then(t => Show(t / 2))")]
    [InlineData("Provide(GetBox(Id).Map(b => b.Total()), new Missing(1)).Then(t => Show(t / 2))")]
    [InlineData("Using(Ok(new Held<int>(1)), h => GetBox(Id).Map(b => b.Total())).Then(t => Show(t / 2))")]
    [InlineData("Note(GetBox(Id).Map(b => b.Total()), 1).Then(t => Show(t / 2))")]
    [InlineData("GetBox(Id).Then(b => Show(1).Note(b.Total()))")]
    [InlineData("GetBox(Id).Then(b => Keep<int>(b.Total())).Then(t => Show(t / 2))")]
    public Task Generate_Should_UseTheTypeOfTheMember_When_AnExtensionMethodHasItsName(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData("GetBox(Id).Then(b => ForEach(b.Many(), i => Show(i / 2)))")]
    [InlineData("GetBox(Id).Then(b => ParallelForEach(b.Many(), i => ShowLater(i / 2)))")]
    [InlineData("from b in GetBox(Id) let m = b.Many() from r in ForEach(m, i => Show(i / 2)) select r")]
    [InlineData("GetBox(Id).Then(b => ForEach(new[] { b.Total() }, i => Show(i / 2)))")]
    [InlineData("GetBox(Id).Then(b => ForEach(new[] { Get.Same(b.Halves().First) }, i => Show(i / 2)))")]
    [InlineData("GetBox(Id).Then(b => ForEach(b.Many(), i => Num(1).Map(o => i / 2).Then(t => Show(t))))")]
    [InlineData("GetBox(Id).Then(b => ForEach(b.Many(), i => ForEach(new[] { i }, j => Show(j / 2)))).Map(x => x[0])")]
    public Task Generate_Should_UseTheItemTypeOfTheMember_When_AnExtensionMethodHasItsName(string body)
        => AssertSameResultAsync<System.Collections.Immutable.ImmutableArray<string>>("ImmutableArray<string>", body);

    [Theory]
    [InlineData("GetBox(Id).Then(b => b.TryTotal(out var t) ? Show(t / 2) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b?.TryTotal(out var t) == true ? Show(t / 2) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Total() is var t ? Show(t / 2) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Halves() is (var t, _) ? Show(t / 2) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Halves() is { First: var t } ? Show(t / 2) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Total() switch { var t when t > 1 => Show(t / 2), _ => Show(0) })")]
    [InlineData("GetBox(Id).Then(b => Id switch { > 1 when b.TryTotal(out var t) => Show(t / 2), _ => Show(0) })")]
    [InlineData("GetBox(Id).Then(b => Id switch { > 1 when b.Total() is var t => Show(t / 2), _ => Show(0) })")]
    [InlineData("from b in GetBox(Id) let t = b.Total() from r in t is var u ? Show(u / 2) : Show(0) select r")]
    public Task Generate_Should_UseTheTypeOfTheMember_When_AVariableOfAConditionReadsIt(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData("GetBox(Id).Then(b => b is { Size: var v } ? Show(v / 2) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b is { Size: var v } && v > 1 ? Show(v / 2) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b switch { { Size: var v } => Show(v / 2), _ => Show(0) })")]
    [InlineData("from b in GetBox(Id) from r in b is { Size: var v } ? Show(v / 2) : Show(0) select r")]
    public Task Generate_Should_UseTheTypeOfTheProperty_When_APatternReadsItFromAStepValue(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData("GetSign(Id).Then(q => q ? Show(1) : Show(2))")]
    [InlineData("GetSign(Id - 4).Then(q => q ? Show(1) : Show(2))")]
    [InlineData("GetBox(Id).Then(b => b.Sure() ? Show(1) : Show(2))")]
    [InlineData("new Sign(Id) ? Show(1) : Show(2)")]
    [InlineData("GetSign(Id).Then(q => (q ? Num(1) : Num(2)).Then(x => Show(x)))")]
    [InlineData("GetSign(Id - 4).Then(q => q ? Show(1) : q.Value is var t ? Show(t) : Show(2))")]
    [InlineData("GetBox(Id).Then(b => Check(1).OrElse(e => b.Sure() ? Num(1) : Num(2))).Then(x => Show(x))")]
    public Task Generate_Should_TakeTheCondition_When_ItsTypeOnlyHasOperatorTrue(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData(
        "GetBox(Id).Then(b => b.Real() switch { > 1 when Get.Out(b.Slot, out var t) => Show(t), _ => Show(0) })")]
    [InlineData("GetBox(Id).Then(b => 5L switch { > 1 when Get.Out(b.Size, out var t) => Show(t), _ => Show(0) })")]
    [InlineData("GetBox(Id).Then(b => 5.5 switch { > 1 when Get.Out(b.Total(), out var t) => Show(t), _ => Show(0) })")]
    [InlineData(
        "from b in GetBox(Id) from r in 5L switch { > 1 when Get.Out(b, out var t) => Show(t), _ => Show(0) } select r")]
    public Task Generate_Should_UseTheTypeOfTheVariable_When_AGuardDeclaresItInAnOutArgument(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData("GetBox(Id).Then(b => b.Total() is var t && t is var u ? Show(u) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.TryTotal(out var t) && t / 2 is var u ? Show(u) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Next() is var n && n.Total() is var u ? Show(u) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Halves() is (var t, _) && t is > 1 and var u ? Show(u) : Show(0))")]
    [InlineData(
        "GetBox(Id).Then(b => Id switch { > 1 when b.Total() is var t && t is var u => Show(u), _ => Show(0) })")]
    [InlineData("GetBox(Id).Then(b => b.Total() switch { var t when t / 2 is var u => Show(u), _ => Show(0) })")]
    public Task Generate_Should_UseTheTypeOfTheMember_When_APatternReadsAnotherVariableOfTheCondition(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData("GetBox(Id).Then(b => Two(b.Total(), 2.0))")]
    [InlineData("GetBox(Id).Then(b => Two(2.0, b.Total()))")]
    [InlineData("GetBox(Id).Then(b => Two(b: 2.0, a: b.Total()))")]
    [InlineData("GetBox(Id).Then(b => Two(b.Total(), (object)2))")]
    [InlineData("GetBox(Id).Then(b => Maybe(b.Total(), (double?)2))")]
    [InlineData("GetBox(Id).Then(b => First(new[] { b.Total(), 0.5 }, b.Total()))")]
    [InlineData("GetBox(Id).Then(b => First(new[] { 1.0 }, b.Total()))")]
    [InlineData("GetBox(Id).Then(b => First([b.Total()], 1.0))")]
    [InlineData("GetBox(Id).Then(b => First(new[] { b.Total() }, 2))")]
    [InlineData("GetBox(Id).Then(b => Call(x => 1.0, b.Total()))")]
    [InlineData("GetBox(Id).Then(b => Call(x => { return 1.0; }, b.Total()))")]
    [InlineData("GetBox(Id).Then(b => Tag(Show(1), b.Total(), 2.0))")]
    [InlineData("GetBox(Id).Then(b => Show(1).Tag(b.Total(), 2.0))")]
    [InlineData("from b in GetBox(Id) let t = b.Total() from r in Two(t, 2.0) select r")]
    [InlineData("GetBox(Id).Then(b => b.TryTotal(out var t) ? Two(t, 2.0).Then(r => Show(r)) : Show(0))")]
    public Task Generate_Should_Compose_When_TheGuessGivesTheSameTypeArguments(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData("GetBox(Id).Then(b => NumD(1).Repl(b.Total())).Then(r => Show(r))")]
    [InlineData("GetBox(Id).Then(b => Repl(NumD(1), b.Total())).Then(r => Show(r))")]
    [InlineData("GetBox(Id).Then(b => Num(1).Repl(b.Total())).Then(r => Show(r))")]
    [InlineData("GetBox(Id).Then(b => NumD(1).Swap(b.Total(), 1)).Then(r => Show(r))")]
    [InlineData("GetBox(Id).Then(b => Pick(Num(1), v => v / 2.0, b.Total())).Then(r => Show(r))")]
    public Task Generate_Should_Compose_When_TheChildStepGivesTheTypeArgument(string body)
        => AssertSameResultAsync<string>("string", body);

    [Fact]
    public void Generate_Should_Compose_When_CSharpInfersTheSameTypeArgumentsForAReferencedStep()
    {
        // arrange
        var library = new CompilationTest(
            """
            using System;
            using Foam;

            namespace Library;

            public static partial class S
            {
                [Step] public partial record Apply<T>(Func<int, T> A, T B) { private string Execute() => A(1) + "/" + B; }
            }
            """,
            "Library").Run();
        library.AssertValid();

        // act
        var run = new CompilationTest(
            "using Library;\n" + CreateSource("string", "GetBox(Id).Then(b => Library.S.Apply(x => 1.5, b.Real()))"),
            reference: library.EmitReference()).Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("GetJudge(Id).Then(q => q ? Show(1) : Show(2))")]
    [InlineData("GetJudge(Id - 4).Then(q => q ? Show(1) : Show(2))")]
    [InlineData("new StrictJudge(Id) ? Show(1) : Show(2)")]
    public Task Generate_Should_TakeTheCondition_When_ItsTypeInheritsOperatorTrue(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData("GetBoth(Id).Then(q => q ? Show(1) : Show(2))")]
    [InlineData("GetBoth(Id - 4).Then(q => q ? Show(1) : Show(2))")]
    [InlineData("new Both(Id > 1) ? Show(1) : Show(2)")]
    public Task Generate_Should_ConvertTheCondition_When_ItsTypeAlsoHasOperatorTrue(string body)
        => AssertSameResultAsync<string>("string", body);

    [Fact]
    public void Generate_Should_CopyTheConditionAsWritten_When_ItsTypeConvertsToBool()
    {
        // act
        var run = new CompilationTest(CreateSource("string", "GetBoth(Id).Then(q => q ? Show(1) : Show(2))")).Run();

        // assert
        run.AssertValid();
        Assert.DoesNotContain("? true : false", run.GetSource("Foam.PlanNodes.Probe.Caller.0"));
    }

    [Theory]
    [InlineData("GetBox(Id).Then(b => Keep(b.Triple())).Then(t => Show(t / 2))")]
    [InlineData("from b in GetBox(Id) let t = b.Triple() from r in Show(t / 2) select r")]
    [InlineData("GetBox(Id).Then(b => b.Triple() is var t ? Show(t / 2) : Show(0))")]
    public Task Generate_Should_KeepTheTypeOfTheExtensionMethod_When_TheValueHasNoSuchMember(string body)
        => AssertSameResultAsync<string>("string", body);

    [Theory]
    [InlineData("GetBox(Id).Then(b => Keep(b.Total())).Then(t => Show(t / 2))", "FOAM206", "Keep<T>(b.Total())")]
    [InlineData("GetBox(Id).Then(b => Two(b.Total(), 2))", "FOAM206", "Two<T>(b.Total(), 2)")]
    [InlineData("GetBox(Id).Then(b => First(b.Many(), b.Total()))", "FOAM206", "First<T>(b.Many(), b.Total())")]
    [InlineData("GetBox(Id).Then(b => Call(x => 1, b.Total()))", "FOAM206", "Call<T>(x => 1, b.Total())")]
    [InlineData("GetBox(Id).Then(b => Keep(b.Named())).Then(t => Show(t))", "FOAM206", "Keep<T>(b.Named())")]
    [InlineData("GetBox(Id).Then(b => Show(1).Mark(b.Total()))", "FOAM206", "Mark<T, U>(b.Total())")]
    [InlineData(
        "GetBox(Id).Then(b => Repl(Num(1), b.Total())).Then(r => Show(r))",
        "FOAM206",
        "Repl<T>(Num(1), b.Total())")]
    [InlineData(
        "GetBox(Id).Then(b => NumD(1).Swap(2.0, b.Total())).Then(r => Show(r))",
        "FOAM206",
        "Swap<T, U>(2.0, b.Total())")]
    [InlineData("GetBox(Id).Then(b => ForEach(b.Many(), i => Keep(i))).Then(a => Show(a))", "FOAM206", "Keep<T>(i)")]
    [InlineData(
        "GetBox(Id).Then(b => b.TryTotal(out var t) ? Keep(t).Then(x => Show(x)) : Show(0))",
        "FOAM206",
        "Keep<T>(t)")]
    [InlineData("GetBox(Id).Then(b => Provide(Show(1), b.Open()))", "FOAM201", "(Held<int>)(b.Open())")]
    [InlineData(
        "GetBox(Id).Then(b => Check(1).OrElse(e => Error(b.Fault()))).Then(x => Show(x))",
        "FOAM201",
        "(Missing)(b.Fault())")]
    [InlineData(
        "GetBox(Id).Then(b => Check(1).MapError(e => b.Error())).Then(x => Show(x))",
        "FOAM201",
        "(Missing)(b.Error())")]
    [InlineData(
        "GetBox(Id).Then(b => Check(1).MapError(e => Flow.Error(b.Error()))).Then(x => Show(x))",
        "FOAM201",
        "(Missing)(b.Error())")]
    public void Generate_Should_AskForTheType_When_ThePlanIsBuiltFromTheGuess(string body, string id, string advice)
    {
        // act
        var run = new CompilationTest(CreateSource("string", body)).Run(true);

        // assert
        var error = Assert.Single(
            run.GeneratorDiagnostics,
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(id, error.Id);
        Assert.Contains(advice, error.GetMessage());
    }

    [Theory]
    [InlineData("GetBox(Id).Then(b => Provide(Show(1), (Held<int>)(b.Open())))")]
    [InlineData("GetBox(Id).Then(b => Check(1).OrElse(e => Error((Missing)(b.Fault())))).Then(x => Show(x))")]
    [InlineData("GetBox(Id).Then(b => Check(1).MapError(e => (Missing)(b.Error()))).Then(x => Show(x))")]
    public Task Generate_Should_Compose_When_TheAuthorFollowsTheAdvice(string body)
        => AssertSameResultAsync<string>("string", body);

    private static string CreateSource(string type, string body)
        => Source.Replace("{TYPE}", type).Replace("{BODY}", body);

    private static Task AssertSameResultAsync<T>(string type, string body)
        => AuthoredResult.AssertSameAsync<T>(CreateSource(type, body), "Probe.Caller");
}
