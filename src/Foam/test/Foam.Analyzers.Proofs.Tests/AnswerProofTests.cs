using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Checks where the answer of a leaf proves a condition, and that every other use of the answer proves nothing.
/// Each case runs with the steps in the same project and in a referenced one.
/// </summary>
public sealed class AnswerProofTests
{
    private const string Checks = """
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Checks.SExtensions;

        namespace Checks;

        public sealed record Item(int Id);
        public sealed record NotFound(int Id);
        public sealed record Denied(int Id);
        public sealed record Transaction;
        public interface IPermissionProof { static abstract string Permission { get; } }
        public sealed class Readable : IPermissionProof { public static string Permission => "read"; }
        public sealed class Writable : IPermissionProof { public static string Permission => "write"; }

        public static partial class S
        {
            [Step] public readonly partial record struct Load(int Id) { private Item Execute() => new(Id); }
            [Step] public readonly partial record struct Log(object? Value) { private void Execute() { } }
            [Step] public readonly partial record struct Refuse(int Id)
            {
                private Result<string> Execute() => Error(new NotFound(Id));
            }
            [Step] public readonly partial record struct Read([Requires<Readable>] Item Item)
            {
                private string Execute() => $"read {Item.Id}";
            }
            [Step] public readonly partial record struct Write([Requires<Writable>] Item Item)
            {
                private string Execute() => $"wrote {Item.Id}";
            }
            [Step] public readonly partial record struct Use<TProof>([Requires(nameof(TProof))] Item Item)
            {
                private string Execute() => $"used {Item.Id}";
            }
            [Step] public readonly partial record struct HasPermission<TProof>(
                string User,
                [Proves(nameof(TProof), When = true)] object Resource)
                where TProof : IPermissionProof
            {
                private async Task<bool> Execute()
                {
                    await Task.Yield();
                    return ((Item)Resource).Id == 1 && (User == "admin" || TProof.Permission == "read");
                }
            }
            [Step] public readonly partial record struct IsHidden([Proves<Readable>(When = false)] Item Item)
            {
                private bool Execute() => Item.Id != 1;
            }
            [Step] public readonly partial record struct Lacks<TProof>([Proves(nameof(TProof), When = false)] Item Item)
            {
                private bool Execute() => Item.Id != 1;
            }
            [Step] public readonly partial record struct TryRead([Proves<Readable>(When = true)] Item Item)
            {
                private Result<bool> Execute() => Item.Id == 3 ? Error(new Denied(3)) : Ok(Item.Id == 1);
            }
            [Step] public readonly partial record struct TryReadLater([Proves<Readable>(When = true)] Item Item)
            {
                private async ValueTask<Result<bool>> Execute()
                {
                    await Task.Yield();
                    return Item.Id == 3 ? Error(new Denied(3)) : Ok(Item.Id == 1);
                }
            }
            [Step] public sealed partial record CheckWrite([Ensures<Writable>] Item Item)
            {
                private static bool IsWritable([Proves<Writable>] Item item) => item.Id == 1;

                private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Denied(Item.Id));
            }
            [Step] public sealed partial record CanReadItem(string User, [Ensures<Readable>] Item Item)
            {
                private IStep<Unit> Execute()
                    => HasPermission<Readable>(User, Item).Then(allowed => allowed ? Ok() : Error(new NotFound(Item.Id)));
            }
            [Step] public sealed partial record Ask(string User, Item Item)
            {
                private IStep<bool> Execute() => HasPermission<Readable>(User, Item);
            }
            [Step] public sealed partial record AskAgain(int Count, Item Item)
            {
                private IStep<bool> Execute()
                    => Count == 0 ? (IStep<bool>)HasPermission<Readable>("u", Item) : AskAgain(Count - 1, Item);
            }
            [Step] public sealed partial record InTransaction<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Provide(Next, new Transaction());
            }
            [Step] public sealed partial record AllowOnError(IStep<bool> Next)
            {
                private IStep<bool> Execute() => Next.OrElse(_ => Ok(true));
            }
            [Step] public sealed partial record ValueOnError<T>(IStep<T> Next, T Value)
            {
                private IStep<T> Execute() => Next.OrElse(_ => Ok(Value));
            }
            [Step] public readonly partial record struct Flip(bool Value) { private bool Execute() => !Value; }
            [Step] public sealed partial record Negate(IStep<bool> Next)
            {
                private IStep<bool> Execute() => Next.Map(answer => !answer);
            }
        }
        """;

    // This step stands next to every case that must fail. It builds, so a broken setup cannot pass as a caught case.
    private const string Control = """
        [Step] public sealed partial record Control(int Id)
        {
            private IStep<string> Execute()
                => from i in Load(Id)
                   from a in HasPermission<Readable>("u", i)
                   from r in a ? (IStep<string>)Read(i) : Refuse(1)
                   select r;
        }
        """;

    private const string Inverted = """

        public readonly struct Inverted(bool value)
        {
            private readonly bool _value = value;

            public static implicit operator Inverted(bool value) => new(value);
            public static bool operator true(Inverted value) => !value._value;
            public static bool operator false(Inverted value) => value._value;
            public static bool operator !(Inverted value) => value._value;
            public static Inverted operator &(Inverted left, Inverted right) => new(left._value && right._value);
            public static Inverted operator |(Inverted left, Inverted right) => new(left._value || right._value);
        }
        """;

    private const string Check = "HasPermission<Readable>(\"u\", i)";
    private const string CheckOther = "HasPermission<Readable>(\"u\", Other)";
    private const string CheckWritable = "HasPermission<Writable>(\"u\", i)";
    private const string ReadElseRefuse = "(IStep<string>)Read(i) : Refuse(1)";
    private const string RefuseElseRead = "(IStep<string>)Refuse(1) : Read(i)";
    private const string Test = "a ? " + ReadElseRefuse;
    private const string Pass = "a ? Ok() : Error(new NotFound(1))";

    [Theory]
    [InlineData(Check, Test)]
    [InlineData("new Checks.S." + Check, Test)]
    [InlineData("HasPermission<R>(resource: i, user: \"u\")", Test)]
    [InlineData(Check, "!a ? " + RefuseElseRead)]
    [InlineData(Check, "((a)) ? " + ReadElseRefuse)]
    [InlineData(Check, "(!(a)) ? " + RefuseElseRead)]
    // The answer false proves the condition.
    [InlineData("IsHidden(i)", "a ? " + RefuseElseRead)]
    [InlineData("IsHidden(i)", "!a ? " + ReadElseRefuse)]
    [InlineData("Lacks<Readable>(i)", "a ? " + RefuseElseRead)]
    // The leaf can fail.
    [InlineData("TryRead(i)", Test)]
    [InlineData("TryReadLater(i)", Test)]
    [InlineData("TryRead(i).MapError(_ => new NotFound(9))", Test)]
    // These operators and wrappers return the same answer.
    [InlineData(Check + ".Map(x => x)", Test)]
    [InlineData(Check + ".Then(x => Ok(x))", Test)]
    [InlineData(Check + ".Do(x => Log(x))", Test)]
    [InlineData("InTransaction(" + Check + ")", Test)]
    [InlineData("InTransaction<bool>(TryRead(i))", Test)]
    public Task Run_Should_FollowTheAnswer_When_AConditionalTestsItDirectly(string answer, string result)
        => AssertFollowsAnswer(Query(answer, result));

    [Theory]
    [InlineData("from i in Load(Id) where CanReadItem(\"u\", i) from r in Read(i) select r")]
    [InlineData("Load(Id).Then(i => " + Check + ".Then(a => " + Test + "))")]
    [InlineData("from i in Load(Id) from a in " + Check + " where " + Pass + " from r in Read(i) select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " let b = a let c = b from r in c ? " + ReadElseRefuse
        + " select r")]
    [InlineData("from i in Load(Id) let o = (object)i from a in HasPermission<Readable>(\"u\", o) from r in " + Test
        + " select r")]
    [InlineData("Load(Id).Then(i => WhenAll(HasPermission<Readable>(\"admin\", i), "
        + "HasPermission<Writable>(\"admin\", i)).Then((a, w) => w ? Write(i).Then(_ => " + Test + ") : Refuse(1)))")]
    [InlineData("Load(Id).Then(i => Validate(TryRead(i), CheckWrite(i)).Then((a, _) => " + Test + "))")]
    [InlineData("from i in Load(Id) from a in " + Check + " from w in HasPermission<Writable>(\"admin\", i) "
        + "from r in a ? (w ? Write(i).Then(_ => Read(i)) : Refuse(1)) : Refuse(1) select r")]
    // The proof holds in the rest of the branch, also in a loop.
    [InlineData("Load(Id).Then(i => " + Check
        + ".Then(a => a ? ForEach(new[] { i }, x => Read(i)).Then(_ => Read(i)) : Refuse(1)))")]
    [InlineData("Load(Id).Then(i => ForEach(new[] { i }, x => HasPermission<Readable>(\"u\", x)"
        + ".Then(a => a ? (IStep<string>)Read(x) : Refuse(1))).Then(all => Ok(all[0])))")]
    public Task Run_Should_FollowTheAnswer_When_TheTestCoversTheRead(string plan) => AssertFollowsAnswer(plan);

    [Theory]
    // The true branch of '&&' runs when every operand is true. 'Strict' is false when the plan runs.
    [InlineData(Check, "a && !Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "!Strict && a ? " + ReadElseRefuse)]
    [InlineData(Check, "a && !Strict && Id < 9 ? " + ReadElseRefuse)]
    [InlineData(Check, "!Strict && (Id < 9 && a) ? " + ReadElseRefuse)]
    [InlineData(Check, "((a) && (!Strict)) ? " + ReadElseRefuse)]
    [InlineData(Check, "(Strict || Id < 9) && a ? " + ReadElseRefuse)]
    [InlineData(Check, "a && (Strict ? false : true) ? " + ReadElseRefuse)]
    [InlineData(Check, "a && !Strict ? (Id < 9 ? (IStep<string>)Read(i) : Refuse(2)) : Refuse(1)")]
    [InlineData("TryRead(i)", "a && !Strict ? " + ReadElseRefuse)]
    // The type of the operand is known only after linking when the steps are in the same project.
    [InlineData(Check, "a && i.Id == 1 ? " + ReadElseRefuse)]
    [InlineData(Check, "i.Id.Equals(1) && a ? " + ReadElseRefuse)]
    [InlineData(Check, "a && i is { Id: > 0 } c ? " + ReadElseRefuse)]
    [InlineData(Check, "a && i is { Id: > 0 } c && c.Id == 1 ? (IStep<string>)Read(c) : Refuse(1)")]
    // The variable is another name of the answer.
    [InlineData(Check, "a is var b && b ? " + ReadElseRefuse)]
    // A negated condition swaps the outcomes.
    [InlineData(Check, "!!a ? " + ReadElseRefuse)]
    [InlineData(Check, "!(!a) ? " + ReadElseRefuse)]
    [InlineData(Check, "!(!a || Strict) ? " + ReadElseRefuse)]
    [InlineData(Check, "!(a && !Strict) ? " + RefuseElseRead)]
    [InlineData(Check, "!a || Strict ? " + RefuseElseRead)]
    // The false branch of '||' runs when every operand is false.
    [InlineData("IsHidden(i)", "a || Strict ? " + RefuseElseRead)]
    [InlineData("IsHidden(i)", "Strict || a ? " + RefuseElseRead)]
    [InlineData("IsHidden(i)", "a || Strict || Id > 9 ? " + RefuseElseRead)]
    [InlineData("IsHidden(i)", "a || i.Id != 1 ? " + RefuseElseRead)]
    [InlineData("IsHidden(i)", "!a && !Strict ? " + ReadElseRefuse)]
    [InlineData("IsHidden(i)", "!(a || Strict) ? " + ReadElseRefuse)]
    public Task Run_Should_FollowTheAnswer_When_TheAnswerIsAnOperand(string answer, string result)
        => AssertFollowsAnswer(Query(answer, result));

    [Theory]
    [InlineData("from i in Load(Id) from a in " + Check + " where a && !Strict ? Ok() : Error(new NotFound(1)) "
        + "from r in Read(i) select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " where a && i.Id == 1 ? Ok() : Error(new NotFound(1)) "
        + "from r in Read(i) select r")]
    [InlineData("from i in Load(Id) from a in IsHidden(i) where a || Strict ? Error(new NotFound(1)) : Ok() "
        + "from r in Read(i) select r")]
    [InlineData("Load(Id).Do(i => " + Check + ".Then(a => a && !Strict ? Ok() : Error(new NotFound(1))))"
        + ".Then(i => Read(i))")]
    [InlineData("from i in Load(Id) from a in " + Check + " let b = a from r in b && !Strict ? " + ReadElseRefuse
        + " select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " from f in Flip(Strict) from r in a && f ? "
        + ReadElseRefuse + " select r")]
    [InlineData("Load(Id).Then(i => ForEach(new[] { i }, x => HasPermission<Readable>(\"u\", x)"
        + ".Then(a => a && x.Id == 1 ? (IStep<string>)Read(x) : Refuse(1))).Then(all => Ok(all[0])))")]
    [InlineData("from i in Load(Id) from a in " + Check + " let isFirst = i.Id == 1 from r in a && isFirst ? "
        + ReadElseRefuse + " select r")]
    [InlineData("Load(Id).Then(i => WhenAll(" + Check + ", Flip(Strict)).Then((a, f) => a && f ? " + ReadElseRefuse
        + "))")]
    [InlineData("from i in Load(Id) from a in " + Check + " from n in Ok((bool?)Strict) from r in a && n == false ? "
        + ReadElseRefuse + " select r")]
    [InlineData("from i in Load(Id) from a in IsHidden(i) from r in a || Strict ? (IStep<string>)Refuse(1) "
        + ": (Id > 9 ? (IStep<string>)Refuse(2) : Read(i)) select r")]
    [InlineData("Load(Id).Then(i => " + Check + ".Then(a => a && i.Id == 1 "
        + "? (Id > 9 ? (IStep<string>)new App.Run(Id - 1, Strict, Other, Items) : Read(i)) : Refuse(1)))")]
    // Both answers hold in the true branch, and in the false branch of '||'.
    [InlineData("from i in Load(Id) from a in " + Check + " from b in " + CheckOther + " from r in a && b ? "
        + "Read(Other).Then(_ => Read(i)) : Refuse(1) select r")]
    [InlineData("from i in Load(Id) from a in IsHidden(i) from b in " + CheckOther + " from r in a || !b ? "
        + "Refuse(1) : Read(Other).Then(_ => Read(i)) select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " from w in HasPermission<Writable>(\"admin\", i) "
        + "from r in a && w ? Write(i).Then(_ => Read(i)) : Refuse(1) select r")]
    [InlineData("Load(Id).Then(i => WhenAll(HasPermission<Readable>(\"admin\", i), "
        + "HasPermission<Writable>(\"admin\", i)).Then((a, w) => w && a ? Write(i).Then(_ => Read(i)) : Refuse(1)))")]
    [InlineData("from i in Load(Id) from a in " + Check + " from w in HasPermission<Writable>(\"admin\", i) "
        + "from r in (w || Strict) && a ? " + ReadElseRefuse + " select r")]
    public Task Run_Should_FollowTheAnswer_When_TheCombinedTestCoversTheRead(string plan) => AssertFollowsAnswer(plan);

    [Theory]
    [InlineData("a && Strict ? " + ReadElseRefuse)]
    // The true branch never runs.
    [InlineData("a && !a ? " + ReadElseRefuse)]
    [InlineData("a && false ? " + ReadElseRefuse)]
    public void Link_Should_AcceptTheRead_When_TheAnswerIsAnOperand(string result)
        => AssertFails(Caller(Query(Check, result)), "");

    [Theory]
    [InlineData(Check + ".Then(a => a && i.Id == 1 ? Ok() : Error(new NotFound(1)))")]
    [InlineData("from a in " + Check + " where a && i.Id == 1 ? Ok() : Error(new NotFound(1)) select default(Unit)")]
    public void Link_Should_AcceptThePromise_When_TheAnswerIsAnOperand(string plan) => AssertFails(Promise(plan), "");

    [Theory]
    [InlineData(Check + ".Then(_ => Ok())")]
    [InlineData(Check + ".Then(a => a ? Error(new NotFound(1)) : Ok())")]
    [InlineData(Check + ".Then(a => !a ? Ok() : Error(new NotFound(1)))")]
    [InlineData(Check + ".Then(a => a ? Ok() : Ok())")]
    [InlineData("from a in " + Check + " where a ? Error(new NotFound(1)) : Ok() select default(Unit)")]
    [InlineData("IsHidden(i).Then(_ => Ok())")]
    [InlineData("IsHidden(i).Then(a => " + Pass + ")")]
    [InlineData("IsHidden(i).Then(a => !a ? Error(new NotFound(1)) : Ok())")]
    [InlineData("Ask(\"u\", i).Then(a => " + Pass + ")")]
    [InlineData("AskAgain(2, i).Then(a => " + Pass + ")")]
    [InlineData(Check + ".Map(_ => default(Unit))")]
    public void Link_Should_RejectThePromise_When_TheAnswerIsIgnoredOrSwapped(string plan)
        => AssertFails(Promise(plan), "FOAM402");

    [Theory]
    [InlineData(Check)]
    [InlineData("i.Id == 1 ? (IStep<bool>)" + Check + " : Run(i)")]
    public void Link_Should_RejectThePromise_When_ACompositionReturnsTheAnswer(string plan)
        => AssertFails(
            Promise(plan)
                .Replace("IStep<Unit>", "IStep<bool>", StringComparison.Ordinal)
                .Replace(" Run(i)", " new App.Run(i)", StringComparison.Ordinal),
            "FOAM402");

    [Theory]
    // The answer is ignored, or the branches are swapped.
    [InlineData(Check, "Read(i)")]
    [InlineData(Check, "a ? " + RefuseElseRead)]
    [InlineData(Check, "!a ? " + ReadElseRefuse)]
    [InlineData("IsHidden(i)", "Read(i)")]
    [InlineData("IsHidden(i)", "a ? " + ReadElseRefuse)]
    [InlineData("IsHidden(i)", "!a ? " + RefuseElseRead)]
    [InlineData("Lacks<Readable>(i)", "a ? " + ReadElseRefuse)]
    [InlineData("TryRead(i)", "Read(i)")]
    // The answer is about another permission.
    [InlineData(CheckWritable, Test)]
    // The answer was computed or replaced.
    [InlineData(Check + ".Map(x => !x)", Test)]
    [InlineData(Check + ".Map(x => !x)", "!a ? " + ReadElseRefuse)]
    [InlineData(Check + ".Map(_ => true)", Test)]
    [InlineData(Check + ".Then(_ => Ok(true))", Test)]
    [InlineData(Check + ".Then(x => x ? Ok(true) : Ok(true))", Test)]
    [InlineData(Check + ".Then(x => Flip(x))", Test)]
    [InlineData("Negate(" + Check + ")", Test)]
    [InlineData("(Strict ? (IStep<bool>)" + Check + " : Ok(true))", Test)]
    [InlineData("(Strict ? (IStep<bool>)" + Check + " : " + CheckOther + ")", Test)]
    // OrElse turns an error into an answer.
    [InlineData("TryRead(i).OrElse(_ => Ok(true))", Test)]
    [InlineData("TryRead(i).OrElse(e => e switch { Denied => Ok(true), _ => e })", Test)]
    [InlineData("TryRead(i).OrElse(_ => TryRead(Other))", Test)]
    [InlineData("TryRead(i).OrElse(_ => TryRead(Other))", "a ? (IStep<string>)Read(Other) : Refuse(1)")]
    [InlineData("TryRead(i).OrElse(_ => Error(new NotFound(1)))", Test)]
    [InlineData("AllowOnError(TryRead(i))", Test)]
    [InlineData("ValueOnError<bool>(TryRead(i), true)", Test)]
    [InlineData("InTransaction<bool>(TryRead(i).OrElse(_ => Ok(true)))", Test)]
    // Only the answer itself counts, alone or as an operand.
    [InlineData(Check, "a == true ? " + ReadElseRefuse)]
    [InlineData(Check, "a == false ? " + ReadElseRefuse)]
    [InlineData(Check, "a != false ? " + ReadElseRefuse)]
    [InlineData(Check, "a is true ? " + ReadElseRefuse)]
    [InlineData(Check, "a is true or false ? " + ReadElseRefuse)]
    [InlineData(Check, "1 switch { _ when a && Strict => (IStep<string>)Read(i), _ => Refuse(1) }")]
    [InlineData(Check, "a == true && Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "a is true && Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "(a ? true : true) && Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "a & Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "a | Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "a ^ Strict ? " + ReadElseRefuse)]
    [InlineData("IsHidden(i)", "a | Strict ? " + RefuseElseRead)]
    // Another operand can decide the branch.
    [InlineData(Check, "a || Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "a && Strict ? " + RefuseElseRead)]
    [InlineData(Check, "!(a && Strict) ? " + ReadElseRefuse)]
    [InlineData(Check, "!(!a && Strict) ? " + ReadElseRefuse)]
    [InlineData(Check, "(a || Strict) && Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "a && Strict || Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "Strict || Strict && a ? " + ReadElseRefuse)]
    [InlineData("IsHidden(i)", "a || Strict ? " + ReadElseRefuse)]
    [InlineData("IsHidden(i)", "a && Strict ? " + RefuseElseRead)]
    // The branch runs for the answer that proves nothing.
    [InlineData(Check, "!(a || Strict) ? " + ReadElseRefuse)]
    [InlineData(Check, "!a && Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "(a ? true : true) ? " + ReadElseRefuse)]
    [InlineData(Check, "Strict ? " + ReadElseRefuse)]
    [InlineData(Check, "a switch { true => (IStep<string>)Read(i), false => Refuse(1) }")]
    [InlineData(Check, "Read(a ? i : Other)")]
    // The answer is for another value.
    [InlineData(CheckOther, Test)]
    [InlineData(Check, "a ? (IStep<string>)Read(Other) : Refuse(1)")]
    [InlineData(Check, "a && Strict ? (IStep<string>)Read(Other) : Refuse(1)")]
    // A composition returns the answer.
    [InlineData("Ask(\"u\", i)", Test)]
    [InlineData("AskAgain(2, i)", Test)]
    public void Link_Should_RequireTheCheck_When_TheAnswerDoesNotDecide(string answer, string result)
        => AssertFails(Caller(Query(answer, result)), "FOAM401");

    [Theory]
    // The path that failed the test goes on.
    [InlineData("from i in Load(Id) from a in " + Check + " from _ in a ? (IStep<Unit>)Ok() : Log(1) from r in Read(i) "
        + "select r")]
    [InlineData("from i in Load(Id) where " + Check + ".Then(a => " + Pass + ").OrElse(_ => Ok()) from r in Read(i) "
        + "select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " where a && Strict ? Ok() : Ok() from r in Read(i) "
        + "select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " where a || Strict ? Ok() : Error(new NotFound(1)) "
        + "from r in Read(i) select r")]
    // The answer was computed or replaced.
    [InlineData("from i in Load(Id) from a in " + Check + " let b = !a from r in b ? " + ReadElseRefuse + " select r")]
    [InlineData("from i in Load(Id) from t in " + Check
        + ".Map(a => (Ok: true, Item: i)) from r in t.Ok ? (IStep<string>)Read(t.Item) : Refuse(1) select r")]
    [InlineData("Load(Id).Then(i => Validate(TryRead(i), CheckWrite(i)).OrElse(_ => Ok((true, default(Unit))))"
        + ".Then((a, _) => " + Test + "))")]
    // Two answers are crossed.
    [InlineData("from i in Load(Id) from a in " + Check + " from b in " + CheckOther + " from r in b ? "
        + ReadElseRefuse + " select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " from b in " + CheckWritable + " from r in b ? "
        + ReadElseRefuse + " select r")]
    [InlineData("from i in Load(Id) from a in " + CheckWritable + " from b in " + CheckOther + " from r in a && b ? "
        + ReadElseRefuse + " select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " from w in " + CheckWritable
        + " from r in (w || Strict) && a ? (IStep<string>)Write(i) : Refuse(1) select r")]
    [InlineData("Load(Id).Then(i => WhenAll(" + CheckWritable + ", " + Check + ").Then((a, b) => " + Test + "))")]
    [InlineData("Load(Id).Then(i => WhenAll(" + CheckOther + ", " + Check + ").Then((a, b) => " + Test + "))")]
    [InlineData("from i in Load(Id) from a in " + Check + " let copy = i with { Id = 2 } "
        + "from r in a ? (IStep<string>)Read(copy) : Refuse(1) select r")]
    [InlineData("Load(Id).Then(i => " + Check
        + ".Then(a => Load(2).Then(j => a ? (IStep<string>)Read(j) : Refuse(1))))")]
    [InlineData("from a in HasPermission<Readable>(\"u\", Other) from _ in ForEach(Items, x => a ? "
        + "(IStep<string>)Read(x) : Refuse(1)) select \"x\"")]
    // The test does not run on every path.
    [InlineData("Load(Id).Then(i => ForEach(Items, x => " + Check + ".Then(a => " + Pass + ")).Then(_ => Read(i)))")]
    [InlineData("from i in Load(Id) from a in " + Check + " from _ in ForEach(Items, x => " + Pass
        + ") from r in Read(i) select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " from _ in WhenAll(" + Pass + ", Read(i)) select \"x\"")]
    [InlineData(
        "from i in Load(Id) where When(Strict, " + Check + ".Then(a => " + Pass + ")) from r in Read(i) select r")]
    [InlineData("from i in Load(Id) from a in " + Check + " where When(a, Log(1)) from r in Read(i) select r")]
    [InlineData(
        "from i in Load(Id) from a in " + Check + " where When(a && Strict, Log(1)) from r in Read(i) select r")]
    [InlineData("from i in Load(Id) where " + Check + ".Map(_ => default(Unit)) from r in Read(i) select r")]
    public void Link_Should_RequireTheCheck_When_TheTestDoesNotCoverTheRead(string plan)
        => AssertFails(Caller(plan), "FOAM401");

    [Theory]
    // FOAM304 says that the step after OrElse replaces every error.
    [InlineData(Test)]
    [InlineData("a ? (IStep<string>)Read(Other) : Refuse(1)")]
    public void Link_Should_RequireTheCheck_When_AnotherStepGivesTheAnswer(string result)
        => AssertFails(Caller(Query("TryRead(i).OrElse(TryRead(Other))", result)), "FOAM304, FOAM401");

    [Theory]
    // FOAM309 says that the handler cannot run. The answer counts as replaced all the same.
    [InlineData(Check + ".OrElse(_ => Ok(true))")]
    [InlineData("AllowOnError(" + Check + ")")]
    [InlineData("ValueOnError<bool>(" + Check + ", true)")]
    [InlineData("InTransaction<bool>(" + Check + ".OrElse(_ => Ok(true)))")]
    public void Link_Should_RequireTheCheck_When_OrElseFollowsALeafThatCannotFail(string answer)
        => AssertFails(Caller(Query(answer, Test)), "FOAM309, FOAM401");

    [Fact]
    public void Link_Should_RequireTheCheck_When_OrElseFollowsAGroupThatCannotFail()
        => AssertFails(
            Caller(
                $"Load(Id).Then(i => WhenAll({Check}, {CheckWritable}).OrElse(_ => Ok((true, true)))"
                    + $".Then((a, w) => {Test}))"),
            "FOAM309, FOAM401");

    [Theory]
    [InlineData("TProof", "TProof", "FOAM401, FOAM407")]
    // The type parameter has the name of the condition that the read requires.
    [InlineData("Readable", "Readable", "FOAM401, FOAM407")]
    [InlineData("TProof", "Checks.Readable", "")]
    public void Link_Should_RequireTheCheck_When_TheCallerPassesItsOwnTypeParameter(
        string parameter,
        string argument,
        string expected)
        => AssertFails(
            $$"""
            public static partial class S
            {
                [Step] public readonly partial record struct Has<TProof>([Proves(nameof(TProof), When = true)] Item Item)
                {
                    private bool Execute() => Item.Id == 1;
                }
            }
            [Step] public sealed partial record Guarded<T, {{parameter}}>(IStep<T> Next, Item Item)
            {
                private IStep<T> Execute()
                    => App.S.Has<{{argument}}>(Item)
                        .Then(a => a ? (IStep<string>)Read(Item) : Refuse(1))
                        .Then(_ => Next);
            }
            """,
            expected);

    [Theory]
    [InlineData("HasPermission<Missing>(\"u\", i)", "a ? Ok(\"\") : Refuse(1)", "")]
    [InlineData("new Checks.S.HasPermission<Missing>(\"u\", i)", "a ? Ok(\"\") : Refuse(1)", "")]
    // The answer proves nothing.
    [InlineData("HasPermission<Missing>(\"u\", i)", "a ? " + ReadElseRefuse, "FOAM401")]
    // The precondition would be lost without a sign if another generator adds the type.
    [InlineData(Check, "a ? (IStep<string>)Use<Missing>(i) : Refuse(1)", "FOAM407")]
    [InlineData("HasPermission<Missing>(\"u\", i)", "a ? (IStep<string>)Use<Missing>(i) : Refuse(1)", "FOAM407")]
    public void Link_Should_ReportOnlyALostPrecondition_When_TheTypeArgumentDoesNotExist(
        string answer,
        string result,
        string expected)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var run = CreateTest(Caller(Query(answer, result)) + "\n" + Control, EmitChecks(fromReference)).Run();

            // assert
            Assert.Equal(expected, Ids(run));
            var errors = CSharpErrors(run)
                .Where(issue => run.Input.ContainsSyntaxTree(issue.Location.SourceTree))
                .Select(static issue => issue.Id);
            Assert.Equal("CS0246", Assert.Single(errors.Distinct()));
        }
    }

    [Theory]
    // The input is an object, so C# boxes the struct and the check receives another value.
    [InlineData("readonly record struct", "Key", "FOAM401")]
    [InlineData("readonly record struct", "string", "FOAM403")]
    [InlineData("sealed record", "Key", "")]
    public void Link_Should_RequireTheCheck_When_TheCheckReceivesABoxedStruct(
        string kind,
        string checkedByAnotherStep,
        string expected)
        => AssertFails(
            Caller("from k in Ok(new Key(Id)) from a in HasPermission<Readable>(\"u\", k) "
                + "from r in a ? (IStep<string>)App.S.ReadKey(k) : Refuse(1) select r")
                + $$"""

            public {{kind}} Key(int Id);
            public static partial class S
            {
                [Step] public sealed partial record CheckKey([Ensures<Readable>] {{checkedByAnotherStep}} Key)
                {
                    private static bool IsReadable([Proves<Readable>] {{checkedByAnotherStep}} key) => key.ToString() == "";

                    private IStep<Unit> Execute() => IsReadable(Key) ? Ok() : Error(new NotFound(1));
                }
                [Step] public readonly partial record struct ReadKey([Requires<Readable>] Key Key)
                {
                    private string Execute() => "";
                }
            }
            """,
            expected);

    [Theory]
    // C# passes the answer to an operator of another type, which can turn it around.
    [InlineData(Check + ".Then(x => Ok<Inverted>(x))", Test)]
    [InlineData(Check + ".Map<bool, Inverted>(x => x)", Test)]
    [InlineData(Check + ".Map(x => (Inverted)x)", Test)]
    [InlineData(Check + ".Map(x => (Inverted)x)", "!a ? " + ReadElseRefuse)]
    [InlineData(Check + ".Map(x => (Inverted)x)", "!a ? " + RefuseElseRead)]
    public void Link_Should_RequireTheCheck_When_AConversionReplacesTheAnswer(string answer, string result)
        => AssertFails(Caller(Query(answer, result)) + Inverted, "FOAM401");

    [Theory]
    // C# converts the answer to the type of the other operand and calls the operators of that type.
    [InlineData("a && new Inverted(Strict) ? " + ReadElseRefuse)]
    [InlineData("new Inverted(Strict) && a ? " + ReadElseRefuse)]
    [InlineData("a || new Inverted(Strict) ? " + RefuseElseRead)]
    [InlineData("(a && new Inverted(Strict)) && Strict ? " + ReadElseRefuse)]
    // This operand converts to a bool. Foam does not follow the conversion.
    [InlineData("a && new Truthy() ? " + ReadElseRefuse)]
    [InlineData("Ok(new Truthy()).Then(v => a && v ? " + ReadElseRefuse + ")")]
    // The type comes from a step.
    [InlineData("Ok(new Inverted(Strict)).Then(v => a && v ? " + ReadElseRefuse + ")")]
    [InlineData("App.S.Invert(Strict).Then(v => a && v ? " + ReadElseRefuse + ")")]
    [InlineData("App.S.Box(Strict).Then(v => a && v.Value ? " + ReadElseRefuse + ")")]
    [InlineData("App.S.Box(Strict).Then(v => a && v == 1 ? " + ReadElseRefuse + ")")]
    [InlineData("App.S.Box(Strict).Then(v => v.Value switch { var x => a && x ? " + ReadElseRefuse + " })")]
    // The condition also declares a pattern variable.
    [InlineData("App.S.Box(Strict).Then(v => a && v.Value && i is { } c ? " + ReadElseRefuse + ")")]
    public void Link_Should_RequireTheCheck_When_AnOperandTakesOverTheOperator(string body)
        => AssertFails(
            Caller($"Load(Id).Then(i => {Check}.Then(a => {body}))") + Inverted + """

            public sealed class Boxed(Inverted value)
            {
                public Inverted Value { get; } = value;

                public static Inverted operator ==(Boxed value, int other) => value.Value;
                public static Inverted operator !=(Boxed value, int other) => value.Value;
                public override bool Equals(object? other) => ReferenceEquals(this, other);
                public override int GetHashCode() => 0;
            }
            public static partial class S
            {
                [Step] public readonly partial record struct Invert(bool Value)
                {
                    private Inverted Execute() => new(Value);
                }
                [Step] public readonly partial record struct Box(bool Value)
                {
                    private Boxed Execute() => new(new(Value));
                }
            }
            public readonly struct Truthy { public static implicit operator bool(Truthy value) => true; }
            """,
            "FOAM401");

    [Theory]
    [InlineData("a && (dynamic)Strict ? " + ReadElseRefuse)]
    [InlineData("App.S.Guess(Strict).Then(v => a && v.Value ? " + ReadElseRefuse + ")")]
    public void Link_Should_RequireTheCheck_When_AnOperandIsDynamic(string body)
    {
        const string steps = """

            public sealed record Guessed(dynamic Value);
            public static partial class S
            {
                [Step] public readonly partial record struct Guess(bool Value)
                {
                    private Guessed Execute() => new(Value);
                }
            }

            """;
        foreach (var fromReference in new[] { false, true })
        {
            // arrange
            var test = CreateTest(
                Caller($"Load(Id).Then(i => {Check}.Then(a => {body}))") + steps + Control,
                EmitChecks(fromReference));
            test.AddReference(
                MetadataReference.CreateFromFile(
                    typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
            test.AddReference(
                MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location));

            // act
            var result = test.Run();

            // assert
            Assert.Equal("FOAM401", Ids(result));
            Assert.Empty(CSharpErrors(result));
        }
    }

    [Theory]
    [InlineData("Log(a = true).Then(_ => " + Test + ")")]
    [InlineData("Log(i = new Item(2)).Then(_ => " + Test + ")")]
    [InlineData("a ? Log(i = new Item(2)).Then(_ => Read(i)) : Refuse(1)")]
    [InlineData("Log(Writes.Set(ref a, true)).Then(_ => " + Test + ")")]
    [InlineData("Log(Writes.Set(ref i, new Item(2))).Then(_ => " + Test + ")")]
    [InlineData("Log(a = true).Then(_ => a && Strict ? " + ReadElseRefuse + ")")]
    // The condition itself writes the answer or the value.
    [InlineData("a && (a = Strict) ? " + ReadElseRefuse)]
    [InlineData("(a = Strict) || a ? " + ReadElseRefuse)]
    [InlineData("a && (i = new Item(2)).Id == 2 ? " + ReadElseRefuse)]
    [InlineData("a && Writes.Set(ref a, true) == 0 ? " + ReadElseRefuse)]
    [InlineData("a && Writes.Set(ref i, new Item(2)) == 0 ? " + ReadElseRefuse)]
    [InlineData("a && Writes.Reset(out i, new Item(2)) ? " + ReadElseRefuse)]
    [InlineData("a && Writes.Run(() => i = new Item(2)) ? " + ReadElseRefuse)]
    public void Link_Should_RequireTheCheck_When_TheAnswerOrTheValueIsWritten(string body)
        => AssertFails(
            Caller($"Load(Id).Then(i => {Check}.Then(a => {body}))") + """

            public static class Writes
            {
                public static int Set<T>(ref T variable, T value) { variable = value; return 0; }
                public static bool Reset<T>(out T variable, T value) { variable = value; return true; }
                public static bool Run(System.Action action) { action(); return true; }
            }
            """,
            "FOAM201, FOAM401");

    [Theory]
    [InlineData(Check + ".Then(_ => Ok())", Check, "true")]
    [InlineData(Check + ".Then(a => a ? Error(new NotFound(1)) : Ok())", Check, "true")]
    [InlineData(Check + ".Map(_ => true).Then(a => " + Pass + ")", Check, "true")]
    [InlineData("IsHidden(i).Then(_ => Ok())", "IsHidden(i)", "false")]
    [InlineData("from a in " + Check + " where a || i.Id == 1 ? Ok() : Error(new NotFound(1)) select default(Unit)",
        Check, "true")]
    public void Link_Should_NameTheAnswer_When_ThePromiseDoesNotTestIt(string plan, string call, string answer)
    {
        foreach (var issue in RunAll(Promise(plan)))
        {
            // assert
            Assert.Equal("FOAM402", issue.Id);
            Assert.StartsWith("'Run' does not establish 'Readable' on 'i'. ", issue.GetMessage());
            Assert.Contains(AnswerAdvice(call, answer), issue.GetMessage());
            Assert.DoesNotContain("before returning success", issue.GetMessage());
        }
    }

    [Theory]
    [InlineData(Check, "Read(i)")]
    [InlineData(Check, "a == true ? " + ReadElseRefuse)]
    [InlineData(Check + ".OrElse(_ => Ok(true))", Test)]
    public void Link_Should_NameTheAnswer_When_TheCallDoesNotTestIt(string answer, string result)
    {
        foreach (var issue in RunAll(Caller(Query(answer, result))))
        {
            // assert
            Assert.Equal("FOAM401", issue.Id);
            Assert.Contains(AnswerAdvice(Check, "true"), issue.GetMessage());
            Assert.DoesNotContain("Check 'i' before", issue.GetMessage());
            Assert.Equal("", issue.Properties["foam.fix"]);
        }
    }

    [Theory]
    [InlineData("[Proves<Archivable>(When = true)] Item Item", "FOAM401")]
    [InlineData("[Proves<Archivable>(When = false)] object Item", "FOAM401")]
    // No step can prove the condition on an item, so the advice is to write one.
    [InlineData("[Proves<Archivable>(When = true)] string Item", "FOAM403")]
    [InlineData("Item Item", "FOAM403")]
    public void Link_Should_ProposeNoCode_When_OnlyAnAnswerProvesTheCondition(string input, string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static App.SExtensions;

            namespace App;

            public sealed record Item(int Id);
            public sealed class Archivable;
            public static partial class S
            {
                [Step] public readonly partial record struct CanArchive({{input}}) { private bool Execute() => true; }
                [Step] public readonly partial record struct Archive([Requires<Archivable>] Item Item)
                {
                    private void Execute() { }
                }
            }
            [Step] public sealed partial record Run(Item Item) { private IStep<Unit> Execute() => Archive(Item); }
            """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal(expected, issue.Id);
        Assert.DoesNotContain("CanArchive", issue.GetMessage());
        Assert.True(string.IsNullOrEmpty(issue.Properties.GetValueOrDefault("foam.fix")));
        Assert.True(string.IsNullOrEmpty(issue.Properties.GetValueOrDefault("foam.candidates")));
        Assert.Equal(
            expected == "FOAM401",
            issue.GetMessage().Contains("Check 'Item' before 'Archive(Item)' on that path.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Load(Id).Then(i => Read(i))")]
    // The answer is for another value, so testing it would not help.
    [InlineData("from i in Load(Id) from a in " + CheckOther + " from r in Read(i) select r")]
    public void Link_Should_ProposeOnlyTheCheck_When_AnAnswerAlsoProvesTheCondition(string plan)
    {
        foreach (var issue in RunAll(Caller(plan)))
        {
            // assert
            Assert.Equal("FOAM401", issue.Id);
            Assert.Equal("Checks.S.CanReadItem", issue.Properties["foam.candidates"]);
            Assert.DoesNotContain("HasPermission", issue.GetMessage());
            Assert.DoesNotContain("IsHidden", issue.GetMessage());
        }
    }

    [Theory]
    [InlineData("HasPermission<Readable>(\"u\", new Item(1)).Then(_ => Ok(\"x\"))", "new Item(1)", "Resource")]
    [InlineData("IsHidden(new Item(1)).Then(_ => Ok(\"x\"))", "new Item(1)", "Item")]
    [InlineData("IsPositive().Then(_ => Ok(\"x\"))", "default: 1", "Value")]
    public void Link_Should_NameTheCondition_When_TheCheckedValueHasNoName(string plan, string found, string input)
    {
        plan = plan.Replace("IsPositive", "App.S.IsPositive", StringComparison.Ordinal);
        var source = Caller(plan) + """

            public static partial class S
            {
                [Step] public readonly partial record struct IsPositive([Proves<Readable>(When = true)] int Value = 1)
                {
                    private bool Execute() => Value > 0;
                }
            }
            """;
        foreach (var issue in RunAll(source))
        {
            // assert
            Assert.Equal("FOAM404", issue.Id);
            // A referenced step has the name of the factory parameter.
            Assert.Contains(
                $"' establishes 'Readable' on input '{input}', but",
                issue.GetMessage(),
                StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"Found '{found}'", issue.GetMessage());
            Assert.Equal("global::Checks.Readable", issue.Properties["foam.fact"]);
        }
    }

    [Theory]
    [InlineData(
        "Leaf([Proves<Writable>(When = true)] Item Project) { private void Execute() { } }",
        "Proves<Writable>(When = true)",
        "'Leaf' declares 'When' on 'Project', but its value is 'Unit', not 'bool'. Remove 'When'. Success is then the "
            + "proof.")]
    [InlineData(
        "Leaf([Proves<Writable>(When = false)] Item Project) { private Result<Unit> Execute() => Ok(); }",
        "Proves<Writable>(When = false)",
        "'Leaf' declares 'When' on 'Project', but its value is 'Unit', not 'bool'. Remove 'When'. Success is then the "
            + "proof.")]
    [InlineData(
        "Leaf([Proves<Writable>(When = true)] Item Project) { private bool? Execute() => true; }",
        "Proves<Writable>(When = true)",
        "'Leaf' declares 'When' on 'Project', but its value is 'bool?', not 'bool'. Remove 'When'. Success is then the "
            + "proof.")]
    [InlineData(
        "Leaf<TProof, T>([Proves(nameof(TProof), When = true)] Item Project, T Value) "
            + "{ private T Execute() => Value; }",
        "Proves(nameof(TProof), When = true)",
        "'Leaf' declares 'When' on 'Project', but its value is 'T', not 'bool'. Remove 'When'. Success is then the "
            + "proof.")]
    [InlineData(
        "Leaf(int Id) { [return: Proves<Writable>(When = true)] private Item Execute() => new(Id); }",
        "Proves<Writable>(When = true)",
        "'Leaf' declares 'When' on its return value. 'When' applies only to an input. Remove 'When'. Success is then "
            + "the proof.")]
    [InlineData(
        "Leaf<TProof>(int Id) { [return: Proves(nameof(TProof), When = true)] private bool Execute() => Id > 0; }",
        "Proves(nameof(TProof), When = true)",
        "'Leaf' declares 'When' on its return value. 'When' applies only to an input. Remove 'When'. Success is then "
            + "the proof.")]
    public void Inspect_Should_RejectWhen_When_TheStepHasNoAnswer(string leaf, string site, string message)
        => AssertDeclaration(leaf, "FOAM408", DiagnosticSeverity.Error, site, message);

    [Theory]
    [InlineData(
        "Leaf([Proves<Readable>] Item Resource) { private bool Execute() => Resource.Id == 1; }",
        "Proves<Readable>",
        "'Leaf' returns a 'bool', but success alone proves 'Readable' on 'Resource', also when the answer is 'false'. "
            + "Write 'When = true' if the answer decides.")]
    [InlineData(
        "Leaf([Proves<Readable>] Item Resource) { private Result<bool> Execute() => Ok(true); }",
        "Proves<Readable>",
        "'Leaf' returns a 'bool', but success alone proves 'Readable' on 'Resource', also when the answer is 'false'. "
            + "Write 'When = true' if the answer decides.")]
    [InlineData(
        "Leaf<TProof>([Proves(nameof(TProof))] Item Resource) { private bool Execute() => Resource.Id == 1; }",
        "Proves(nameof(TProof))",
        "'Leaf' returns a 'bool', but success alone proves 'TProof' on 'Resource', also when the answer is 'false'. "
            + "Write 'When = true' if the answer decides.")]
    public void Inspect_Should_Warn_When_SuccessProvesWithoutTheAnswer(string leaf, string site, string message)
        => AssertDeclaration(leaf, "FOAM409", DiagnosticSeverity.Warning, site, message);

    [Fact]
    public void Inspect_Should_ReportOnlyTheUnknownName_When_WhenNamesNoTypeParameter()
        => AssertFails(
            """
            [Step] public readonly partial record struct Leaf<TProof>([Proves("TProf", When = true)] Item Resource)
            {
                private bool Execute() => true;
            }
            """,
            "FOAM406");

    [Theory]
    [InlineData("Leaf([Proves<Readable>(When = true)] Item Resource) { private bool Execute() => true; }")]
    [InlineData("Leaf([Proves<Readable>(When = false)] Item Resource) { private bool Execute() => true; }")]
    [InlineData("Leaf([Requires<Readable>] Item Resource) { private bool Execute() => true; }")]
    [InlineData("Leaf([Proves<Readable>] Item Resource) { private bool? Execute() => true; }")]
    [InlineData("Leaf(int Id) { [return: Proves<Readable>] private bool Execute() => true; }")]
    public void Inspect_Should_ReportNothing_When_TheAnswerIsDeclaredOrDoesNotMatter(string leaf)
        => AssertFails("[Step] public readonly partial record struct " + leaf, "");

    [Fact]
    public void Link_Should_KeepBothProofs_When_ALeafAlsoProvesByItsSuccess()
    {
        // The warning is about the first condition only.
        const string leaf = """

            public static partial class S
            {
                [Step] public readonly partial record struct Both(
                    [Proves<Writable>] [Proves<Readable>(When = true)] Item Item)
                {
                    private bool Execute() => Item.Id == 1;
                }
            }
            """;
        AssertFails(
            Caller("from i in Load(Id) from a in App.S.Both(i) from w in Write(i) from r in " + Test + " select r")
                + leaf,
            "FOAM409");
        AssertFails(
            Caller("from i in Load(Id) from a in App.S.Both(i) from w in Write(i) from r in Read(i) select r")
                + leaf,
            "FOAM401, FOAM409");
    }

    [Theory]
    // A wrong declaration proves nothing, also if the project turns its diagnostic off.
    [InlineData("readonly partial record struct Wrong([Proves<Readable>(When = true)] Item Item) "
        + "{ private void Execute() { } }", "FOAM401, FOAM408")]
    [InlineData("readonly partial record struct Wrong([Proves<Readable>(When = false)] Item Item) "
        + "{ private void Execute() { } }", "FOAM401, FOAM408")]
    [InlineData("sealed partial record Wrong([Proves<Readable>(When = true)] Item Item) "
        + "{ private IStep<bool> Execute() => " + "HasPermission<Readable>(\"u\", Item); }", "FOAM401, FOAM405")]
    [InlineData("sealed partial record Wrong([Proves<Readable>(When = true)] Item Item) "
        + "{ private IStep<bool> Execute() => " + "Ok(true); }", "FOAM401, FOAM405")]
    public void Link_Should_RequireTheCheck_When_TheDeclarationIsRejected(string step, string expected)
    {
        var declaration = "\npublic static partial class S { [Step] public " + step + " }";
        AssertFails(
            Caller("from i in Load(Id) from _ in App.S.Wrong(i) from r in Read(i) select r") + declaration,
            expected);
        if (step.Contains("IStep<bool>", StringComparison.Ordinal))
        {
            AssertFails(Caller(Query("App.S.Wrong(i)", Test)) + declaration, expected);
        }
    }

    [Theory]
    [InlineData("App.S.Create(Id)", "Create(int Id) { [return: Proves<Readable>(When = true)]")]
    [InlineData(
        "App.S.Create<Readable>(Id)",
        "Create<TProof>(int Id) { [return: Proves(nameof(TProof), When = true)]")]
    public void Link_Should_RequireTheCheck_When_WhenIsOnAReturnValue(string call, string step)
        => AssertFails(
            Caller($"from i in {call} from r in Read(i) select r")
                + $"\npublic static partial class S {{ [Step] public readonly partial record struct {step} private Item Execute() => new(Id); }} }}",
            "FOAM401, FOAM408");

    [Theory]
    [InlineData(ReportDiagnostic.Suppress)]
    [InlineData(ReportDiagnostic.Warn)]
    public void Link_Should_RequireTheCheck_When_ALibraryHidesAProofWithoutAnAnswer(ReportDiagnostic option)
        => Assert.Equal(
            ("FOAM408", "FOAM401"),
            RunWithLibrary(
                """
                public static partial class S
                {
                    [Step] public readonly partial record struct Bad<P>([Proves<Readable>(When = true)] Item Item, P Value)
                    {
                        private P Execute() => Value;
                    }
                }
                """,
                "FOAM408",
                option,
                Query("App.S.Bad<bool>(i, true)", Test)));

    [Theory]
    [InlineData(ReportDiagnostic.Default, "FOAM409")]
    [InlineData(ReportDiagnostic.Suppress, "")]
    public void Link_Should_AcceptTheSameCalls_When_ALibraryHidesThatAProofIgnoresTheAnswer(
        ReportDiagnostic option,
        string reported)
    {
        const string step = """
            public static partial class S
            {
                [Step] public readonly partial record struct Seen([Proves<Readable>] Item Item)
                {
                    private bool Execute() => true;
                }
            }
            """;
        (string Plan, string Expected)[] cases =
        [
            ("from i in Load(Id) from a in App.S.Seen(i) from r in Read(i) select r", ""),
            ("from i in Load(Id) from a in App.S.Seen(i) from r in Write(i) select r", "FOAM401")
        ];
        foreach (var (plan, expected) in cases)
        {
            Assert.Equal((reported, expected), RunWithLibrary(step, "FOAM409", option, plan));
        }
    }

    [Theory]
    [InlineData("[Proves<Checks.Readable>(When = true)]", "bool", "")]
    [InlineData("[Proves<Checks.Readable>(When = false)]", "bool", "FOAM401")]
    [InlineData("[Proves<Checks.Readable>(When = true)]", "bool?", "FOAM401")]
    public void Link_Should_ReadTheGroupedFactory_When_AnAssemblyDeclaresTheAnswerByHand(
        string attribute,
        string value,
        string expected)
    {
        // arrange
        var checks = new CompilationTest(Checks, "Checks").Run().EmitReference();
        var package = new CompilationTest(
            $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            namespace Package;
            public static partial class Proof
            {
                [Step, StepContract]
                public sealed record Ask({{attribute}} Checks.Item Item) : IStep<{{value}}>
                {
                    private static readonly Plan<Ask, {{value}}> s_plan = new(
                        PlanNode.LeafAsync<Ask, {{value}}>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<{{value}}> IStep<{{value}}>.Plan => s_plan;

                    private ValueTask<Result<{{value}}>> Execute(StepContext context)
                        => new(Flow.Ok<{{value}}>(true));
                }
            }
            public static class ProofExtensions
            {
                extension(Proof)
                {
                    [StepFactory] public static Proof.Ask Ask({{attribute}} Checks.Item item) => new(item);
                }
            }
            """,
            "Package",
            checks).Run().EmitReference();
        var test = CreateTest(
            Caller(Query("Proof.Ask(i)", value == "bool" ? Test : "Read(i)")) + "\n" + Control,
            checks);
        test.Add("global using Package;", "Imports.cs");
        test.AddReference(package);

        // act
        var result = test.Run();

        // assert
        Assert.Equal(expected, Ids(result));
        Assert.Empty(CSharpErrors(result));
    }

    [Fact]
    public void Generate_Should_RepeatWhen_When_OtherProjectsCallTheFactory()
    {
        // act
        var result = new CompilationTest(Checks).Run();

        // assert
        result.AssertValid();
        Assert.Equal(["Foam.ProvesAttribute(\"TProof\", When = true)"], Attributes("HasPermission", 1));
        Assert.Equal(["Foam.ProvesAttribute<Checks.Readable>(When = false)"], Attributes("IsHidden", 0));
        Assert.Equal(["Foam.ProvesAttribute<Checks.Readable>(When = true)"], Attributes("TryRead", 0));
        Assert.Equal(["Foam.EnsuresAttribute<Checks.Writable>"], Attributes("CheckWrite", 0));
        Assert.Empty(Attributes("Ask", 1));
        // A leaf with a condition cannot be replaced with another step.
        Assert.DoesNotContain("CanReplace", Contract("IsHidden"));
        Assert.Contains("CanReplace", Contract("Load"));

        IEnumerable<string> Attributes(string factory, int index)
            => result.Output.GetTypeByMetadataName("Checks.SExtensions")!
                .GetMembers(factory).OfType<IMethodSymbol>().Single().Parameters[index]
                .GetAttributes().Select(static attribute => attribute.ToString()!);

        string Contract(string step)
            => result
                .Output.GetTypeByMetadataName("Checks.S+" + step)!
                .GetAttributes()
                .Single(static attribute => attribute.AttributeClass!.Name == nameof(StepContractAttribute))
                .ToString()!;
    }

    [Theory]
    [InlineData("from i in Load(Id) where CheckWrite(i) select \"x\"", true)]
    [InlineData("from i in Load(Id) from a in " + Check + " select \"x\"", false)]
    [InlineData("from i in Load(Id) from a in IsHidden(i) select \"x\"", false)]
    public void Generate_Should_LeaveTheAnswerOutOfTheInspectionModel_When_SuccessDoesNotProveTheCondition(
        string plan,
        bool isListed)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = CreateTest(Caller(plan), EmitChecks(fromReference)).Run();

            // assert
            result.AssertValid();
            Assert.Equal(
                isListed,
                result.GetSource("Foam.PlanNodes.App.Run.0").Contains("InputConditions", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Link_Should_CheckTheCallerAgain_When_TheDeclaredAnswerChanges()
    {
        // arrange
        var test = CreateTest(Caller(Query("IsHidden(i)", "a ? " + RefuseElseRead)), checks: null);
        var before = test.Run();

        // act
        test.Replace("Checks.cs", Checks.Replace("When = false", "When = true", StringComparison.Ordinal));
        var after = test.Run();

        // assert
        Assert.Equal(("", "FOAM401"), (Ids(before), Ids(after)));
    }

    private static string Query(string answer, string result)
        => $"from i in Load(Id) from a in {answer} from r in {result} select r";

    private static string Promise(string plan)
        => $$"""
        [Step] public sealed partial record Run([Ensures<Readable>] Item i)
        {
            private IStep<Unit> Execute() => {{plan}};
        }
        """;

    private static string AnswerAdvice(string call, string answer)
        => $"'{call}' proves 'Readable' only when its answer is '{answer}'. "
            + $"Test the answer in a conditional, alone or as an operand of '{(answer == "true" ? "&&" : "||")}'.";

    // The one error of the source, with the steps in the same project and in a referenced one.
    private static IEnumerable<Diagnostic> RunAll(string source)
        => new[] { false, true }.Select(fromReference =>
        {
            var result = CreateTest(source + "\n" + Control, EmitChecks(fromReference)).Run();
            Assert.Empty(CSharpErrors(result));
            return Assert.Single(
                result.GeneratorDiagnostics,
                static issue => issue.Severity == DiagnosticSeverity.Error);
        });

    private static void AssertDeclaration(
        string leaf,
        string id,
        DiagnosticSeverity severity,
        string site,
        string message)
    {
        // act
        var result = CreateTest("[Step] public readonly partial record struct " + leaf, checks: null).Run();

        // assert
        var issue = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal((id, severity), (issue.Id, issue.Severity));
        Assert.Equal(
            $"{message} See https://chillicream.com/docs/foam/diagnostics/{id.ToLowerInvariant()} or "
                + $"docs/diagnostics/{id.ToLowerInvariant()}.md in the Foam package.",
            issue.GetMessage());
        Assert.Equal(
            site,
            result.Input.SyntaxTrees.Single(static tree => tree.FilePath == "Steps.cs")
                .GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Empty(CSharpErrors(result));
    }

    private static async Task AssertFollowsAnswer(string plan)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var outcome = await ExecuteAsync(Caller(plan), fromReference);

            // assert
            Assert.Equal(("read 1", "refused"), outcome);
        }
    }

    private static string Caller(string plan)
        => $$"""
        [Step] public sealed partial record Run(int Id, bool Strict, Item Other, Item[] Items)
        {
            private IStep<string> Execute() => {{plan}};
        }
        """;

    private static CompilationTest CreateTest(string source, MetadataReference? checks)
    {
        source = """
            using Foam;
            using Checks;
            using static Foam.Flow;
            using static Checks.SExtensions;
            using R = Checks.Readable;

            namespace App;

            """ + source;
        var test = new CompilationTest(source, reference: checks);
        if (checks is null)
        {
            test.Add(Checks, "Checks.cs");
        }
        return test;
    }

    // The diagnostics of a library that configures the id, and those of a project that calls its step.
    private static (string Library, string Caller) RunWithLibrary(
        string step,
        string id,
        ReportDiagnostic option,
        string plan)
    {
        var checks = EmitChecks(fromReference: true);
        var library = CreateTest(step, checks);
        library.SetOptions(library.Compilation.Options.WithSpecificDiagnosticOptions([new(id, option)]));
        var built = library.Run();
        var caller = new CompilationTest(
            $$"""
            using Foam;
            using App;
            using Checks;
            using static Foam.Flow;
            using static Checks.SExtensions;

            namespace Other;

            {{Caller(plan)}}
            {{Control}}
            """,
            "Other",
            checks);
        caller.AddReference(built.EmitReference());
        var result = caller.Run();
        Assert.Empty(CSharpErrors(result));
        return (Ids(built), Ids(result));
    }

    private static MetadataReference? EmitChecks(bool fromReference)
        => fromReference ? new CompilationTest(Checks, "Checks").Run().EmitReference() : null;

    private static async Task<(string Allowed, string Refused)> ExecuteAsync(string source, bool fromReference)
    {
        source += """

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<string> Execute(int id)
                    => await new StepExecutor().ExecuteAsync(new Run(id, false, new(id), [])) switch
                    {
                        string text => text,
                        _ => "refused"
                    };
            }
            """;
        var checks = fromReference ? new CompilationTest(Checks, "Checks").Run() : null;
        var run = CreateTest(source, checks?.EmitReference()).Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());

        var context = new AssemblyLoadContext(nameof(AnswerProofTests), isCollectible: true);
        try
        {
            if (checks is not null)
            {
                Load(context, checks);
            }
            var probe = Load(context, run).GetType("App.Probe", throwOnError: true)!.GetMethod("Execute")!;
            return (await (Task<string>)probe.Invoke(null, [1])!, await (Task<string>)probe.Invoke(null, [2])!);
        }
        finally
        {
            context.Unload();
        }

        static System.Reflection.Assembly Load(AssemblyLoadContext context, RunResult result)
        {
            using var image = new MemoryStream();
            Assert.True(result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }

    private static void AssertFails(string source, string expected)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = CreateTest(source + "\n" + Control, EmitChecks(fromReference)).Run();

            // assert
            Assert.Equal(expected, Ids(result));
            Assert.Empty(CSharpErrors(result));
        }
    }

    private static string Ids(RunResult result)
        => string.Join(
            ", ",
            result.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal));

    private static IEnumerable<Diagnostic> CSharpErrors(RunResult result)
        => result.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity == DiagnosticSeverity.Error);
}
