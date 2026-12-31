using static Foam.Analyzers.Tests.WrapperProofFixture;

namespace Foam.Analyzers.Tests;

public sealed class WrapperProofPropagationTests
{
    [Theory]
    [InlineData("LoadChecked(Id).Then(p => Guarded(p, GetItem(Id))).Map(y => y.Id)")]
    // The type parameter has a constraint.
    [InlineData("from p in GetItem(Id) from r in CheckFirst(p, Ok(p)) from w in Write(p) select w.Id")]
    [InlineData("from p in GetItem(Id) from r in Ok(p).Within() from s in CheckFirst(r, Give(r)) from w in Write(r) select w.Id")]
    // No call checks a value here. The step that loads the value proves the fact.
    [InlineData("LoadChecked(Id).Then(p => Guarded(p, Ok(p with { Id = 3 }))).Map(y => y.Id)")]
    // The wrapper proves a fact about its result or its value.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from r in Relay(p, GetItem(Id)) from w in Write(r) select w.Id")]
    [InlineData("from p in GetItem(Id) from r in CheckFirst(p, GetItem(Id)) from w in Write(p) select w.Id")]
    [InlineData("from p in GetItem(Id) from r in CheckFirst<Item>(p, Ok(p)) from w in Write(p) select w.Id")]
    public Task Generate_Should_PassTheCheckedObject_When_TheValueOfAWrapperIsChecked(string body)
        => AssertPassesCheckedObjectAsync(body);

    // The type of the child is the declared type of the input, also when that is a type parameter of the outer wrapper.
    [Theory]
    [InlineData("Outer<T>([Requires<Writable>] T Value, IStep<T> Next) where T : class { private IStep<T> Execute() => Guarded(Value, Next); }")]
    [InlineData("Outer<T>([Requires<Writable>] T Value, IStep<T> Next) where T : class { private IStep<T> Execute() => Guarded<T>(Value, Next); }")]
    [InlineData("Outer<T>([Requires<Writable>] T Value, IStep<T> Next) where T : class { private IStep<T> Execute() => Next.GuardedLast(Value); }")]
    [InlineData("Outer<T>([Requires<Writable>] T Value, IStep<T> Next) where T : class { private IStep<T> Execute() => Guarded(Value, Within(Next)); }")]
    [InlineData("Outer<T>([Ensures<Writable>] T Value, IStep<T> Next) where T : class { private IStep<T> Execute() => CheckFirst(Value, Next); }")]
    [InlineData("Outer([Requires<Writable>] Item Value, IStep<Item> Next) { private IStep<Item> Execute() => Guarded(Value, Next); }")]
    [InlineData("Outer<T>(T Value, IStep<T> Next) where T : class { private IStep<T> Execute() => CanWriteAny(Value).Then(_ => Guarded(Value, Next)); }")]
    public async Task Generate_Should_CountTheCheck_When_AWrapperPassesItsChildOn(string outer)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, library) = Run(
                "from p in GetItem(Id) where CanWrite(p) from y in App.S.Outer(p, GetItem(Id)) from w in Write(p) select w.Id",
                setup,
                "public static partial class S { [Step] public partial record " + outer + " }");

            // assert
            Assert.Empty(await run.AnalyzeAsync());
            run.AssertValid();
            await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", -5);
        }
    }

    [Fact]
    public async Task Generate_Should_RequireACheck_When_AWrapperPassesAnUncheckedValueOn()
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, _) = Run(
                "from p in GetItem(Id) where CanWrite(p) from y in App.S.Outer(p, GetItem(Id)) select y.Id",
                setup,
                "public static partial class S { [Step] public partial record Outer<T>(T Value, IStep<T> Next) { private IStep<T> Execute() => Guarded(Value, Next); } }");

            // assert
            var issue = Assert.Single(await run.AnalyzeAsync());
            Assert.True(IsMissingCheck(run, issue, "Guarded(Value, Next)"), issue.ToString());
        }
    }

    // C# guesses an overload inside the child, but the operation that produces the value has a certain type.
    [Theory]
    [InlineData("Ok(Shared.Take(Shared.Loader)).Then(_ => GetItem(Id))")]
    [InlineData("Ok(Shared.Take(Shared.Loader)).Map(_ => new Item(Id))")]
    [InlineData("GetNumber(Id).Then(n => Ok(Shared.Take(Shared.Loader))).Map(_ => new Item(Id))")]
    [InlineData("GetItem(Id).Do(_ => Ok(Shared.Take(Shared.Loader)).Then(_ => Ok()))")]
    [InlineData("Ok(Shared.Take(Shared.Loader)).Then(x => Rename(x))")]
    [InlineData("Ok(Shared.Take(Shared.Loader)).Map(x => (Item)x)")]
    [InlineData("(Id > 0 ? Ok(Shared.Take(Shared.Loader)).Then(_ => GetItem(Id)) : GetItem(Id))")]
    // C# rejects a conditional whose branches have different types.
    [InlineData("(Id > 0 ? GetItem(Id) : GetItem(Id).Map(_ => Shared.Same(Shared.Loader)))")]
    [InlineData("WhenAll(GetItem(Id), Ok(Shared.Take(Shared.Loader))).Map((a, b) => a)")]
    [InlineData("WhenAll(GetItem(Id), Ok(Shared.Take(Shared.Loader))).Do((a, b) => Ok()).Map((a, b) => a)")]
    [InlineData("WhenAll(GetItem(Id), Ok(Shared.Take(Shared.Loader))).Map(t => t.Item1)")]
    [InlineData("(from t in WhenAll(GetItem(Id), Ok(Shared.Take(Shared.Loader))) select t.Item1)")]
    [InlineData("(from i in GetItem(Id) let g = Shared.Take(Shared.Loader) select i)")]
    [InlineData("(from g in Ok(Shared.Take(Shared.Loader)) from i in GetItem(Id) select i)")]
    public async Task Generate_Should_CountTheCheck_When_TheChildDiscardsAGuess(string child)
    {
        foreach (var call in new[] { child + ".GuardedLast(p)", $"Guarded(p, {child})" })
        {
            foreach (var setup in Enum.GetValues<Setup>())
            {
                // act
                var (run, library) = Run(
                    $"from p in GetItem(Id) where CanWrite(p) from y in {call} select y.Id",
                    setup);

                // assert
                Assert.Empty(await run.AnalyzeAsync());
                run.AssertValid();
                await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", 5);
                await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", -5);
            }
        }
    }
}
