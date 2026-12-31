using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A wrapper that turns errors of its child into a value. A denied check inside it must never count as a check.
/// </summary>
public sealed partial class RecoveringWrapperTests
{
    private const string Domain = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        namespace Shop;

        public interface IHidden;
        public sealed record NotFound(int Id) : IHidden;
        public sealed record Denied(int Id) : IHidden;
        public sealed record Broken(int Id);
        public sealed record Entry(int Id);
        public sealed class Writable;
        public sealed class Session;

        public static partial class S
        {
            [Step] public readonly partial record struct GetEntry(int Id)
            {
                private Result<Entry> Execute() => Id < 9 ? Ok(new Entry(Id)) : Error(new NotFound(Id));
            }
            [Step] public sealed partial record CanWrite([Ensures<Writable>] Entry Entry)
            {
                private static bool IsWritable([Proves<Writable>] Entry entry) => entry.Id == 1;

                private IStep<Unit> Execute() => IsWritable(Entry) ? Ok() : Error(new Denied(Entry.Id));
            }
            [Step] public readonly partial record struct Check(int Id)
            {
                private Result<Unit> Execute() => Id != 3 ? Ok() : Error(new Broken(Id));
            }
            [Step] public readonly partial record struct GetNumber(int Id)
            {
                private Result<int> Execute() => Id < 9 ? Ok(Id) : Error(new NotFound(Id));
            }
            [Step] public readonly partial record struct SignIn(int Id)
            {
                private Result<Unit> Execute() => Id > 0 ? Ok() : Error(new Denied(Id));
            }
            [Step] public readonly partial record struct GetWritable(int Id)
            {
                [return: Ensures<Writable>]
                private IStep<Entry> Execute() => from e in S.GetEntry(Id) where S.CanWrite(e) select e;
            }
            [Step] public readonly partial record struct Rename([Requires<Writable>] Entry Entry)
            {
                private Result<string> Execute() => Ok("renamed " + Entry.Id);
            }
            [Step] public readonly partial record struct RenameAny([Requires<Writable>] Entry? Entry)
            {
                private Result<string> Execute() => Ok("renamed " + Entry?.Id);
            }
        }

        // Foam cannot list the errors of a handwritten step.
        public sealed class Unlisted(int id) : IStep<Entry>
        {
            private static readonly Plan<Unlisted, Entry> s_plan = new(
                PlanNode.LeafAsync<Unlisted, Entry>(static (ref step, _) => step.Execute(), CallContract.Empty, []));

            IPlan<Entry> IStep<Entry>.Plan => s_plan;

            private ValueTask<Result<Entry>> Execute()
                => ValueTask.FromResult<Result<Entry>>(id == 1 ? Ok(new Entry(id)) : Error(new Denied(id)));
        }

        """;

    private const string Wrappers = """
        using Foam;
        using static Foam.Flow;
        using static Shop.SExtensions;
        namespace Shop;

        public static partial class S
        {
            [Step] public sealed partial record OrNull<T>(IStep<T> Next) where T : class
            {
                private IStep<T?> Execute()
                    => Next.Map(x => (T?)x).OrElse(error => error switch { IHidden => Ok<T?>(null), _ => error });
            }
            [Step] public sealed partial record OrGuest(IStep<Entry> Next)
            {
                private IStep<Entry> Execute()
                    => Next.OrElse(error => error switch { IHidden => Ok(new Entry(2)), _ => error });
            }
            [Step] public sealed partial record OrGiven<T>(IStep<T> Next, T Given)
            {
                private IStep<T> Execute() => Next.OrElse(error => error switch { IHidden => Ok(Given), _ => error });
            }
            [Step] public sealed partial record OrSkip(IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Next.OrElse(error => error switch { IHidden => Ok(), _ => error });
            }
            [Step] public sealed partial record Audit<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next;
            }
            [Step] public sealed partial record Hide(IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => OrSkip(Next);
            }
            [Step] public sealed partial record HideWhen(bool Active, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Active ? OrSkip(Next) : Next;
            }
            [Step] public sealed partial record Rewrite(IStep<Unit> Next)
            {
                private IStep<Unit> Execute()
                    => Next.MapError(error => error switch { NotFound n => new Broken(n.Id), _ => error });
            }
            [Step] public sealed partial record TryCheck(Entry Entry)
            {
                private IStep<Unit> Execute() => OrSkip(CanWrite(Entry));
            }
            [Step] public sealed partial record WithTry(IStep<Unit> Next, Entry Entry)
            {
                private IStep<Unit> Execute() => OrSkip(CanWrite(Entry)).Then(_ => Next);
            }
            [Step] public sealed partial record SkipThenSignIn(int Id, IStep<Unit> Next)
            {
                private IStep<Unit> Execute()
                    => Next.OrElse(error => error switch { IHidden => Ok(), _ => error }).Then(_ => SignIn(Id));
            }
            [Step] public sealed partial record HideOneOf(bool Active, IStep<Unit> Next)
            {
                private IStep<Unit> Execute()
                    => Active
                        ? Next.OrElse(error => error switch { Denied => Ok(), _ => error })
                        : Next.OrElse(error => error switch { NotFound => Ok(), _ => error });
            }
            [Step] public sealed partial record SkipInSession(IStep<Unit> Next)
            {
                private IStep<Unit> Execute()
                    => Provide(Next.OrElse(error => error switch { IHidden => Ok(), _ => error }), new Session());
            }
        }

        """;

    // The same wrappers, but each of them handles every error of its child.
    private static readonly string s_catchAllWrappers = RecoveringSwitch().Replace(Wrappers, "_ => $1");

    // Every row lets a denied check through, so the write behind it must not build.
    private static readonly string[] s_swallowedChecks =
    [
        "from e in GetEntry(Id) where OrSkip(CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where CanWrite(e).OrSkip() from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(OrSkip(CanWrite(e))) from r in Rename(e) select r",
        "from e in GetEntry(Id) where new S.OrSkip(new S.CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where TryCheck(e) from r in Rename(e) select r",
        "from e in GetEntry(Id) where WithTry(Check(Id), e) from r in Rename(e) select r",
        "GetEntry(Id).Then(e => e is { Id: > 0 } same ? OrSkip(CanWrite(same)).Then(_ => Rename(same)) : Ok(\"\"))",
        "GetEntry(Id).Then(e => ForEach(new[] { e }, x => OrSkip(CanWrite(x)).Then(_ => Rename(x)))).Map(_ => \"\")",
        "from e in GetEntry(Id) where Audit(OrSkip(CanWrite(e))) from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(Audit(CanWrite(e))) from r in Rename(e) select r",
        "from e in GetEntry(Id) where Hide(CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where HideWhen(Flag, CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where HideOneOf(Flag, CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where SkipInSession(CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(from a in Check(Id) from b in CanWrite(e) select b) from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(from b in CanWrite(e) from a in Check(Id) select a) from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(Flag ? CanWrite(e) : CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where Flag ? OrSkip(CanWrite(e)) : CanWrite(e) from r in Rename(e) select r",
        "from e in GetEntry(Id) let same = e where OrSkip(CanWrite(same)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(CanWrite(e)).OrElse(error => error switch { _ => error }) from r in Rename(e) select r",
        "GetEntry(Id).Then(e => OrSkip(CanWrite(e)).Then(_ => Rename(e)))",
        "GetEntry(Id).Then(e => CanWrite(e).OrSkip().Then(_ => Rename(e)))",
        "GetEntry(Id).Do(e => OrSkip(CanWrite(e))).Then(e => Rename(e))",
        "GetEntry(Id).Then(e => WhenAll(OrSkip(CanWrite(e)), Check(Id)).Then((a, b) => Rename(e)))",
        "GetEntry(Id).Then(e => Validate(OrSkip(CanWrite(e)), Check(Id)).Then((a, b) => Rename(e)))",
        "from e in GetEntry(Id) where Provide(OrSkip(CanWrite(e)), new Session()) from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(Provide(CanWrite(e), new Session())) from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(WhenAll(CanWrite(e), Check(Id)).Map((a, b) => a)) from r in Rename(e) select r",
        "from e in GetEntry(Id) from n in OrNull(from c in CanWrite(e) select e) from r in Rename(e) select r",
        "from n in OrNull(GetWritable(Id)) from r in RenameAny(n) select r",
        "from n in GetWritable(Id).OrNull() from r in RenameAny(n) select r",
        "from n in OrGuest(GetWritable(Id)) from r in Rename(n) select r",
        "from n in OrGiven(GetWritable(Id), new Entry(2)) from r in Rename(n) select r",
        "from e in GetEntry(Id) from n in OrGiven(from c in CanWrite(e) select e, e) from r in Rename(n) select r",
        "from e in GetEntry(Id) from n in OrGiven(GetWritable(Id), e) from r in Rename(e) select r",
        "from n in Audit(OrNull(GetWritable(Id))) from r in RenameAny(n) select r",
        "from n in OrNull(Audit(GetWritable(Id))) from r in RenameAny(n) select r"
    ];

    // Every row proves the fact on each path that reaches the write.
    private static readonly string[] s_provenWrites =
    [
        "from e in GetEntry(Id) where CanWrite(e) from r in Rename(e) select r",
        "from e in GetEntry(Id) where Audit(CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where Rewrite(CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where CanWrite(e) from r in OrNull(Rename(e)) select r ?? \"\"",
        "from e in GetEntry(Id) where CanWrite(e) where OrSkip(Check(Id)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where CanWrite(e) where OrSkip(CanWrite(e)) from r in Rename(e) select r",
        "from e in GetEntry(Id) where OrSkip(CanWrite(e)) where CanWrite(e) from r in Rename(e) select r",
        "from e in GetEntry(Id) from r in OrNull(from c in CanWrite(e) from w in Rename(e) select w) select r ?? \"\"",
        "OrNull(from e in GetWritable(Id) from w in Rename(e) select w).Map(r => r ?? \"\")"
    ];

    public static MatrixTheoryData<string, bool, bool> SwallowedChecks { get; } =
        new(s_swallowedChecks, [false, true], [false, true]);

    public static MatrixTheoryData<string, bool, bool> ProvenWrites { get; } =
        new(s_provenWrites, [false, true], [false, true]);

    [Theory]
    [MemberData(nameof(SwallowedChecks))]
    public void Link_Should_RejectTheWrite_When_AWrapperSwallowsTheCheck(string body, bool isImported, bool handlesAll)
        => AssertRejectsWrite(RunCase(body, isImported, handlesAll));

    [Theory]
    [MemberData(nameof(ProvenWrites))]
    public void Link_Should_AcceptTheWrite_When_AWrapperCannotSkipTheCheck(
        string body,
        bool isImported,
        bool handlesAll)
        => Assert.Empty(Errors(RunCase(body, isImported, handlesAll)));

    [Fact]
    public void CatchAllWrappers_Should_KeepNoErrorSwitch_When_TheHandlerReturnsAValue()
        // Only Rewrite, which maps one error to another, still has its switch.
        => Assert.Single(ErrorSwitch().Matches(s_catchAllWrappers));

    [GeneratedRegex(@"error => error switch \{ (?:IHidden|Denied|NotFound) => (Ok.*?\)), _ => error \}")]
    private static partial Regex RecoveringSwitch();

    [GeneratedRegex("error switch")]
    private static partial Regex ErrorSwitch();

    private static void AssertRejectsWrite(RunResult run)
    {
        var errors = Errors(run).ToArray();
        Assert.True(
            errors is ["FOAM401"],
            string.Join(
                "\n",
                run.GeneratorDiagnostics.AddRange(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))));
    }

    private static IEnumerable<string> Errors(RunResult run)
        => run
            .GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
            .Select(static issue => issue.Id);

    private static RunResult RunCase(string body, bool isImported, bool handlesAll = false, string result = "string")
    {
        var wrappers = handlesAll ? s_catchAllWrappers : Wrappers;
        var step = $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            using Shop;
            namespace App;

            [Step] public sealed partial record Case(int Id, bool Flag)
            {
                private IStep<{{result}}> Execute() => {{body}};
            }
            """;
        if (!isImported)
        {
            var local = new CompilationTest(Domain);
            local.Add(wrappers, "Wrappers.cs");
            local.Add(step, "Case.cs");
            return local.Run();
        }

        var library = new CompilationTest(Domain, "Shop");
        library.Add(wrappers, "Wrappers.cs");
        var produced = library.Run();
        produced.AssertValid();
        return new CompilationTest(step, reference: produced.EmitReference(metadataOnly: true)).Run();
    }
}
