using static Foam.Analyzers.Tests.WrapperProofFixture;

namespace Foam.Analyzers.Tests;

public sealed class WrapperChildTypeTests
{
    [Theory]
    // A type argument or a cast in the child states the type that C# would guess.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded<Item>(p, Ok(Shared.Same(Shared.Loader))) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, Ok((Item)Shared.Take(Shared.Loader))) select y.Id")]
    public Task Generate_Should_PassTheCheckedObject_When_TheValueOfAWrapperIsChecked(string body)
        => AssertPassesCheckedObjectAsync(body);

    // C# chooses another overload once the steps have their interface, and then the wrapper receives a converted object.
    [Theory]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, Ok(Shared.Take(Shared.Loader))) select y.Id", "Guarded(p, Ok(Shared.Take(Shared.Loader)))")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, GetItem(Id).Map(i => Shared.Take(Shared.Loader))) select y.Id", "Guarded(p, GetItem(Id).Map(i => Shared.Take(Shared.Loader)))")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in GetItem(Id).Map(i => Shared.Take(Shared.Loader)).GuardedLast(p) select y.Id", "GetItem(Id).Map(i => Shared.Take(Shared.Loader)).GuardedLast(p)")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, GetBox(Id).Map(b => p.Choose(b.First))) select y.Id", "Guarded(p, GetBox(Id).Map(b => p.Choose(b.First)))")]
    // The guess is right, but Foam cannot be sure of it.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from g in Ok(Shared.Same(Shared.Loader)).Then(x => Give(x)) from y in ForEach(new[] { g }, i => Guarded(p, Ok(i))) select y[0].Id", "Guarded(p, Ok(i))")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from t in WhenAll(GetItem(Id), Ok(Shared.Same(Shared.Loader)).Then(x => Give(x))) from y in Guarded(p, Ok(t.Item2)) select y.Id", "Guarded(p, Ok(t.Item2))")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, Unguarded(p, Ok(Shared.Same(Shared.Loader)))) select y.Id", "Guarded(p, Unguarded(p, Ok(Shared.Same(Shared.Loader))))")]
    public void Generate_Should_NotCountTheCheck_When_TheTypeOfTheChildIsAGuess(string body, string call)
    {
        // The overload is certain when the steps are in the referenced project, so these setups have the leaves here.
        foreach (var setup in new[] { Setup.Local, Setup.ReferencedWrapper })
        {
            // act
            var (run, _) = Run(body, setup);

            // assert
            Assert.Contains(
                run.GeneratorDiagnostics,
                diagnostic => IsMissingCheck(run, diagnostic, call));
        }
    }

    // Foam wrote the guessed type of the value into the plan. That is reported on its own, and the check still counts.
    [Theory]
    [InlineData("Ok({V}).Then(_ => GetItem(Id))")]
    [InlineData("Ok({V}).Map(x => (Item)x)")]
    [InlineData("GetNumber(Id).Then(n => Ok({V})).Map(_ => new Item(Id))")]
    [InlineData("(Id > 0 ? Ok({V}).Then(_ => GetItem(Id)) : GetItem(Id))")]
    [InlineData("WhenAll(GetItem(Id), Ok({V})).Map((a, b) => a)")]
    [InlineData("(from i in GetItem(Id) let g = {V} select i)")]
    [InlineData("(from g in Ok({V}) from i in GetItem(Id) select i)")]
    public async Task Analyze_Should_RejectOnlyTheValue_When_TheChildDiscardsAWrongGuess(string child)
    {
        const string value = "Shared.TakeAll(new[] { Shared.Loader })";
        foreach (var call in new[] { child + ".GuardedLast(p)", $"Guarded(p, {child})" })
        {
            var body = $"from p in GetItem(Id) where CanWrite(p) from y in {call} select y.Id";
            foreach (var setup in Enum.GetValues<Setup>())
            {
                if (setup is Setup.Local or Setup.ReferencedWrapper)
                {
                    // act
                    var (run, _) = Run(body.Replace("{V}", value, StringComparison.Ordinal), setup);

                    // assert
                    Assert.Empty(run.GeneratorDiagnostics);
                    var issue = Assert.Single(await run.AnalyzeAsync());
                    var site = issue
                        .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                        .ToString(issue.Location.SourceSpan);
                    Assert.Equal((setup, "FOAM206", value), (setup, issue.Id, site));
                    Assert.Contains("Cast the value to 'Lib.Copy'", issue.GetMessage(), StringComparison.Ordinal);
                }
                else
                {
                    await AssertSameAsync(body.Replace("{V}", value, StringComparison.Ordinal), setup);
                }
                await AssertSameAsync(body.Replace("{V}", "(Copy)" + value, StringComparison.Ordinal), setup);
            }
        }

        static async Task AssertSameAsync(string body, Setup setup)
        {
            var (run, library) = Run(body, setup);
            Assert.Empty(await run.AnalyzeAsync());
            run.AssertValid();
            await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", -5);
        }
    }

    // The guess is right, but Foam cannot be sure of it. C# has nothing to guess when the steps are referenced.
    [Theory]
    [InlineData("Ok(Shared.Same(Shared.Loader))")]
    [InlineData("Within(Ok(Shared.Same(Shared.Loader)))")]
    [InlineData("Ok(Shared.Same(Shared.Loader)).Map(x => x)")]
    [InlineData("Ok(Shared.Same(Shared.Loader)).Then(x => Give(x))")]
    [InlineData("Ok(Shared.Same(Shared.Loader)).Then(x => GetNumber(Id).Map(_ => x))")]
    [InlineData("Ok(Shared.Same(Shared.Loader)).Do(_ => Ok())")]
    [InlineData("(Id > 0 ? GetItem(Id).Map(_ => Shared.Same(Shared.Loader)) : GetItem(Id))")]
    [InlineData("Ok(Shared.Same(Shared.Loader)).Map(x => x with { Id = 3 })")]
    [InlineData("Ok(Shared.Same(Shared.Loader)).Then(x => Give(x)).Then(x => Ok(x with { Id = 3 }))")]
    [InlineData("(Id > 0 ? Ok(Shared.Same(Shared.Loader)) : Ok(p with { Id = 3 }))")]
    [InlineData("(Id > 0 ? Ok(Shared.Same(Shared.Loader)) : Ok(p))")]
    [InlineData("WhenAll(GetItem(Id), Ok(Shared.Same(Shared.Loader))).Map((a, b) => b)")]
    [InlineData("WhenAll(GetItem(Id), Ok(Shared.Same(Shared.Loader))).Map(t => t.Item2)")]
    [InlineData("(from t in WhenAll(GetItem(Id), Ok(Shared.Same(Shared.Loader))) select Id > 0 ? t.Item1 : t.Item2)")]
    [InlineData("(from i in GetItem(Id) let g = Shared.Same(Shared.Loader) select g)")]
    [InlineData("(from i in GetItem(Id) let g = Shared.Same(Shared.Loader) let h = g select h)")]
    [InlineData("(from g in Ok(Shared.Same(Shared.Loader)) from i in GetItem(Id) select g)")]
    public async Task Generate_Should_NotCountTheCheck_When_AGuessReachesTheValueOfTheChild(string child)
    {
        foreach (var call in new[] { child + ".GuardedLast(p)", $"Guarded(p, {child})" })
        {
            var body = $"from p in GetItem(Id) where CanWrite(p) from y in {call} select y.Id";
            foreach (var setup in new[] { Setup.Local, Setup.ReferencedWrapper })
            {
                // act
                var (run, _) = Run(body, setup);

                // assert
                Assert.Contains(run.GeneratorDiagnostics, diagnostic => IsMissingCheck(run, diagnostic, call));
            }

            // act
            var (certain, library) = Run(body, Setup.ReferencedSteps);

            // assert
            Assert.Empty(await certain.AnalyzeAsync());
            certain.AssertValid();
            await AuthoredResult.AssertSameAsync<int>(certain.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<int>(certain.Output, library, "App.Caller", -5);
        }
    }
}
