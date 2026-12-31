using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A wrapper such as <c>Timed(IStep&lt;int&gt; Next)</c> declares the type of its value. The type of the child can be
/// unknown before the generator runs, and a tuple of the child can have other element names.
/// </summary>
public sealed class DeclaredWrapperValueTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;

        namespace Lib;

        public sealed class Writable;
        public sealed class Crate(int id)
        {
            public int Size { get; } = id;
            public string Name => "crate" + Size;
            public string? Label => Size > 0 ? "label" : null;
            public override string ToString() => Name;
        }
        public static partial class S
        {
            [Step] public partial record Load(int Id) { private int Execute() => Id; }
            [Step] public partial record GetCrate(int Id) { private Crate Execute() => new(Id); }
            [Step] public partial record Keep<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Timed(IStep<int> Next) { private IStep<int> Execute() => Next; }
            [Step] public partial record Named(IStep<string?> Next) { private IStep<string?> Execute() => Next; }
            [Step] public partial record Paired(IStep<(int A, string B)> Next)
            {
                private IStep<(int A, string B)> Execute() => Next;
            }
            [Step] public partial record Boxed(IStep<Crate> Next) { private IStep<Crate> Execute() => Next; }
            [Step] public partial record Both(IStep<(Crate First, Crate Second)> Next)
            {
                private IStep<(Crate First, Crate Second)> Execute() => Next;
            }
            // The names stand in the other order, the values do not.
            [Step] public partial record Renamed(IStep<(Crate Second, Crate First)> Next)
            {
                private IStep<(Crate Second, Crate First)> Execute() => S.Both(Next);
            }
            [Step] public partial record Swapped(IStep<(Crate First, Crate Second)> Next)
            {
                private IStep<(Crate First, Crate Second)> Execute() => Next.Map((a, b) => (b, a));
            }
            [Step] public partial record Nested(IStep<((Crate A, Crate B) Pair, Crate Last)> Next)
            {
                private IStep<((Crate A, Crate B) Pair, Crate Last)> Execute() => Next;
            }
            [Step] public sealed partial record Allow([Ensures<Writable>] Crate Value)
            {
                private static bool IsWritable([Proves<Writable>] Crate value) => value.Size > 0;

                private IStep<Unit> Execute() => IsWritable(Value) ? Ok() : Error(new Denied());
            }
            [Step] public partial record Write([Requires<Writable>] Crate Value) { private string Execute() => Value.Name; }
        }
        public sealed record Denied;
        """;

    [Theory]
    [InlineData("Timed(GetCrate(Id).Then(d => Ok(d.Size))).Map(y => \"v\" + y)")]
    [InlineData("Timed(GetCrate(Id).Map(d => d.Size)).Map(y => \"v\" + y)")]
    [InlineData("GetCrate(Id).Then(d => Ok(d.Size)).Timed().Map(y => \"v\" + y)")]
    [InlineData("Timed(from d in GetCrate(Id) select d.Size).Map(y => \"v\" + y)")]
    [InlineData("Timed(Load(Id).Map(n => n + 1)).Map(y => \"v\" + y)")]
    [InlineData("Timed(Timed(GetCrate(Id).Map(d => d.Size))).Map(y => \"v\" + y)")]
    [InlineData("Timed(GetCrate(Id).Map(d => d.Size)).Then(y => Keep(y)).Map(y => \"v\" + y)")]
    [InlineData("Timed(Id > 0 ? GetCrate(Id).Map(d => d.Size) : Ok(3)).Map(y => \"v\" + y)")]
    [InlineData("Named(GetCrate(Id).Map(d => d.Label)).Map(y => y ?? \"none\")")]
    [InlineData("Paired(GetCrate(Id).Map(d => (d.Size, d.Name))).Map(y => y.A + y.B)")]
    [InlineData("from d in GetCrate(Id) from n in Timed(Ok(d.Size)) select \"v\" + n")]
    [InlineData("from y in Timed(GetCrate(Id).Then(d => Ok(d.Size))) select \"v\" + y")]
    [InlineData("from c in Boxed(GetCrate(Id).Map(d => d)) where Allow(c) from y in Write(c) select y")]
    [InlineData("from c in Boxed(from d in GetCrate(Id) where Allow(d) select d) from y in Write(c) select y")]
    [InlineData("Both(WhenAll(GetCrate(Id), GetCrate(1))).Then((a, b) => Allow(a).Then(_ => Write(a)))")]
    [InlineData("from c in GetCrate(Id) where Allow(c) from y in Both(WhenAll(Ok(c), GetCrate(1))).Then((a, b) => Write(a)) select y")]
    [InlineData("Renamed(WhenAll(GetCrate(Id), GetCrate(1))).Then((a, b) => Allow(a).Then(_ => Write(a)))")]
    [InlineData("Renamed(WhenAll(GetCrate(1), GetCrate(Id))).Then((First, Second) => Allow(Second).Then(_ => Write(Second)))")]
    [InlineData("Renamed(WhenAll(GetCrate(1), GetCrate(Id))).Map(x => x.First.Name + x.Second.Name)")]
    [InlineData("Nested(WhenAll(WhenAll(GetCrate(Id), GetCrate(1)), GetCrate(2))).Then((p, c) => Allow(c).Then(_ => Write(c)))")]
    [InlineData("from c in GetCrate(Id) where Allow(c) from y in Nested(WhenAll(WhenAll(Ok(c), GetCrate(1)), GetCrate(2))).Then((p, l) => Ok(p).Then((a, b) => Write(a))) select y")]
    // The wrapper is referenced, and the leaf stands next to the composition.
    [InlineData("Both(WhenAll(App.S.GetOwn(Id), GetCrate(1))).Then((a, b) => Allow(a).Then(_ => Write(a)))")]
    [InlineData("Renamed(WhenAll(App.S.GetOwn(Id), App.S.GetOwn(1))).Then((a, b) => Allow(b).Then(_ => Write(b)))")]
    public async Task Generate_Should_UseTheDeclaredValue_When_AWrapperKeepsTheValueOfItsChild(string body)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            await StepPlacement.AssertSameAsync<string>(Steps, Compose(body), isReferenced, "App.Caller", 5, -5);
        }
    }

    [Theory]
    [InlineData("from c in Boxed(GetCrate(Id).Map(d => d)) from y in Write(c) select y")]
    [InlineData("from c in Boxed(from d in GetCrate(Id) where Allow(d) select new Crate(9)) from y in Write(c) select y")]
    [InlineData("Both(WhenAll(GetCrate(Id), GetCrate(1))).Then((a, b) => Allow(b).Then(_ => Write(a)))")]
    // Both parts have the same type, so only the position tells them apart.
    [InlineData("Renamed(WhenAll(GetCrate(Id), GetCrate(1))).Then((First, Second) => Allow(First).Then(_ => Write(Second)))")]
    [InlineData("from c in GetCrate(Id) where Allow(c) from y in Renamed(WhenAll(Ok(c), GetCrate(1))).Then((a, b) => Write(b)) select y")]
    [InlineData("from c in GetCrate(Id) where Allow(c) from y in Renamed(WhenAll(Ok(c), GetCrate(1))).Then(x => Write(x.First)) select y")]
    [InlineData("from c in GetCrate(Id) where Allow(c) from y in Swapped(WhenAll(Ok(c), GetCrate(1))).Then((a, b) => Write(a)) select y")]
    [InlineData("from c in GetCrate(Id) where Allow(c) from y in Nested(WhenAll(WhenAll(Ok(c), GetCrate(1)), GetCrate(2))).Then((p, l) => Write(l)) select y")]
    [InlineData("from c in GetCrate(Id) where Allow(c) from y in Nested(WhenAll(WhenAll(Ok(c), GetCrate(1)), GetCrate(2))).Then((p, l) => Ok(p).Then((a, b) => Write(b))) select y")]
    [InlineData("Both(WhenAll(App.S.GetOwn(Id), App.S.GetOwn(1))).Then((a, b) => Allow(a).Then(_ => Write(b)))")]
    public async Task Generate_Should_RequireTheCheck_When_TheValueOfTheWrapperIsUnchecked(string body)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var (run, _) = StepPlacement.Run(Steps, Compose(body), isReferenced);
            var issue = Assert.Single(await run.AnalyzeAsync());

            // assert
            Assert.Equal("FOAM401", issue.Id);
            Assert.DoesNotContain(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        }
    }

    private static string Compose(string body)
        => $$"""
            using Foam;
            using Lib;
            using static Foam.Flow;
            using static Lib.SExtensions;

            namespace App;

            public static partial class S
            {
                [Step] public partial record GetOwn(int Id) { private Crate Execute() => new(Id); }
            }
            [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {{body}}; }
            """;
}
