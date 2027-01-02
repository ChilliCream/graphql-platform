using Microsoft.CodeAnalysis;
using static Foam.Analyzers.Tests.WrapperProofFixture;

namespace Foam.Analyzers.Tests;

public sealed class WrapperRequirementTests
{
    [Theory]
    // The earlier value or the author gives the type argument of a generic step in the child.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, Give(p)) select y.Id")]
    [InlineData("from p in GetItem(Id) where IsItem(p) from y in Known(p, Give(p)) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in GuardedLast(Give(p), p) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Give(p).GuardedLast(p) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, Give<Item>(p)) select y.Id")]
    [InlineData("from p in GetItem(Id) where IsItem(p) from y in Known(p, Give<Item>(p)) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Give<Item>(p).GuardedLast(p) select y.Id")]
    // The earlier value alone gives the second type argument of the wrapper.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in GuardedTag(Rename(p), p) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Rename(p).GuardedTag(p) select y.Id")]
    [InlineData("from p in GetItem(Id) where IsItem(p) from y in KnownTag(Rename(p), p) select y.Id")]
    [InlineData("from p in GetItem(Id) where IsItem(p) from y in KnownTag(Give(p), p) select y.Id")]
    // The condition names the type parameter of the child.
    [InlineData("from p in GetItem(Id) where IsItem(p) from y in Known(p, GetItem(Id)) select y.Id")]
    [InlineData("from p in GetItem(Id) where IsItem(p) from y in Known(p, Ok(p)) select y.Id")]
    // A method group with its type argument, and the call that it stands for.
    [InlineData("GetItem(Id).Do(CanWrite).Do(WriteAny<Item>).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(CanWrite).Do(WriteAny<IItem>).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(IsItem).Do(WriteKnown<Item>).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(CanWrite).Do(p => WriteAny(p)).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(IsItem).Do(p => WriteKnown(p)).Map(y => y.Id)")]
    // The pattern turns the 'int?' into an 'int'.
    [InlineData("from n in GetNumber(Id) let m = (int?)n from y in m is { } k ? IsNumber(k).Then(_ => Known(k, Ok(k))) : Ok(0) select y")]
    public Task Generate_Should_PassTheCheckedObject_When_TheValueOfAWrapperIsChecked(string body)
        => AssertPassesCheckedObjectAsync(body);

    [Theory]
    [InlineData("GetItem(Id).Then(p => Guarded(p, GetItem(Id))).Map(y => y.Id)", "Guarded(p, GetItem(Id))")]
    [InlineData("GetItem(Id).Then(p => GetItem(Id).GuardedLast(p)).Map(y => y.Id)", "GetItem(Id).GuardedLast(p)")]
    [InlineData("GetItem(Id).Then(p => Guarded(p, GetNumber(Id).Map(_ => p))).Map(y => y.Id)", "Guarded(p, GetNumber(Id).Map(_ => p))")]
    [InlineData("GetItem(Id).Then(p => Guarded(p, Ok(p with { Id = 3 }))).Map(y => y.Id)", "Guarded(p, Ok(p with { Id = 3 }))")]
    [InlineData("from p in GetItem(Id) from q in GetItem(Id) where CanWrite(q) from y in Guarded(p, GetItem(Id)) select y.Id", "Guarded(p, GetItem(Id))")]
    // The wrapper runs its own condition before the child.
    [InlineData("GetItem(Id).Then(p => Guarded(p, CanWrite(p).Then(_ => GetItem(Id)))).Map(y => y.Id)", "Guarded(p, CanWrite(p).Then(_ => GetItem(Id)))")]
    [InlineData("GetItem(Id).Then(p => Guarded(p, CanWrite(p).Map(_ => p))).Map(y => y.Id)", "Guarded(p, CanWrite(p).Map(_ => p))")]
    [InlineData("from p in GetItem(Id) from a in IsWritable(p) from y in a ? GetItem(3) : (IStep<Item>)Guarded(p, GetItem(Id)) select y.Id", "Guarded(p, GetItem(Id))")]
    // The conversion makes another object than the checked one.
    [InlineData("GetCopy(Id).Do(c => CanWriteAny(c)).Then(c => Guarded(c, GetItem(Id))).Map(y => y.Id)", "Guarded(c, GetItem(Id))")]
    [InlineData("GetCopy(Id).Do(c => CanWriteAny(c)).Then(c => GetItem(Id).GuardedLast(c)).Map(y => y.Id)", "GetItem(Id).GuardedLast(c)")]
    [InlineData("from i in GetItem(Id) from c in GetCopy(Id) where CanWriteAny(c) from y in Guarded(c, Ok(i with { Id = 3 })) select y.Id", "Guarded(c, Ok(i with { Id = 3 }))")]
    [InlineData("from i in GetItem(Id) from c in GetCopy(Id) where CanWriteAny(c) from y in Guarded(c, Ok(i!)) select y.Id", "Guarded(c, Ok(i!))")]
    [InlineData("GetCopy(Id).Do(c => CanWriteAny(c)).Then(c => Guarded<Item>(c, GetItem(Id))).Map(y => y.Id)", "Guarded<Item>(c, GetItem(Id))")]
    [InlineData("from c in GetCopy(Id) where CanWriteAny(c) from y in Guarded(c, Give<Item>(c)) select y.Id", "Guarded(c, Give<Item>(c))")]
    [InlineData("from i in GetItem(Id) from c in GetCopy(Id) where CanWriteAny(c) from y in Guarded(c, Give(i)) select y.Id", "Guarded(c, Give(i))")]
    [InlineData("from i in GetItem(Id) from c in GetCopy(Id) where CanWriteAny(c) from y in Give(i).GuardedLast(c) select y.Id", "Give(i).GuardedLast(c)")]
    [InlineData("from i in GetItem(Id) from c in GetCopy(Id) from r in CheckFirst(c, Ok(i)) from y in Guarded(c, GetCopy(Id)) select y.Id", "Guarded(c, GetCopy(Id))")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in GetBox(Id).Map(b => p.Choose(b.First)).GuardedLast(p) select y.Id", "GetBox(Id).Map(b => p.Choose(b.First)).GuardedLast(p)")]
    [InlineData("from c in GetCopy(Id) where CanWriteAny(c) from y in GuardedTag<Item, Item>(GetItem(Id), c) select y.Id", "GuardedTag<Item, Item>(GetItem(Id), c)")]
    // The check is for another value than the one that gives the type argument.
    [InlineData("from p in GetItem(Id) from q in GetItem(Id) where CanWrite(q) from y in GuardedTag(Rename(p), p) select y.Id", "GuardedTag(Rename(p), p)")]
    // The condition is on the value of the child, which nothing checks before the wrapper has it.
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => GuardedNext(p, GetItem(Id))).Map(y => y.Id)", "GuardedNext(p, GetItem(Id))")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => GuardedBoth(p, LoadChecked(Id))).Map(y => y.Id)", "GuardedBoth(p, LoadChecked(Id))")]
    [InlineData("from p in GetItem(Id) from r in CheckFirst(p, GetItem(Id)) from w in Write(r) select w.Id", "Write(r)")]
    public async Task Generate_Should_RequireACheck_When_TheWrapperReceivesAnUncheckedValue(string body, string call)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, _) = Run(body, setup);

            // assert
            var issue = Assert.Single(await run.AnalyzeAsync());
            Assert.True(IsMissingCheck(run, issue, call), issue.ToString());
            Assert.DoesNotContain(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        }
    }

    [Theory]
    [InlineData("GetItem(Id).Do(WriteAny<Item>).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(CanWrite).Then(p => GetItem(Id)).Do(WriteAny<Item>).Map(y => y.Id)")]
    public async Task Generate_Should_RequireACheck_When_AMethodGroupReceivesAnUncheckedValue(string body)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, _) = Run(body, setup);

            // assert
            var issue = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal((setup, "FOAM401"), (setup, issue.Id));
            Assert.StartsWith("'WriteAny<Item>' requires 'Writable'", issue.GetMessage(), StringComparison.Ordinal);
        }
    }

    // Only the code inside 'Caller' can name the type of the value.
    [Theory]
    [InlineData("from h in Ok(new Hidden(Id)) where CanWrite(h) from y in Guarded(h, Ok(h)) select y.Id")]
    [InlineData("from h in Ok(new Hidden(Id)) where CanWrite(h) from y in Guarded<Hidden>(h, Ok(h)) select y.Id")]
    [InlineData(
        "from h in Ok(new Hidden(Id)) where CanWrite(h) from y in new Lib.S.Guarded<Hidden>(h, Ok(h)) select y.Id")]
    [InlineData("from h in Ok(new Hidden(Id)) where CanWrite(h) from y in Ok(h).GuardedLast(h) select y.Id")]
    [InlineData("from h in Ok(new Hidden(Id)) where CanWrite(h) from y in Guarded(h, Give(h)) select y.Id")]
    [InlineData("from h in Ok(new Hidden(Id)) where CanWrite(h) from y in Guarded(h, Within(Ok(h))) select y.Id")]
    [InlineData("from h in Ok(new Hidden(Id)) from y in Unguarded((h, 1), Ok((h, 2))) select y.Item1.Id")]
    [InlineData("from h in Ok(new Hidden(Id)) from y in Unguarded(new[] { h }, Ok(new[] { h })) select y[0].Id")]
    [InlineData("Ok(new Hidden(Id)).Do(CanWrite).Do(WriteAny<Hidden>).Map(h => h.Id)")]
    public async Task Generate_Should_PassTheCheckedObject_When_ItsTypeIsPrivate(string body)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, library) = Run(body, setup, HiddenItem);

            // assert
            Assert.Empty(await run.AnalyzeAsync());
            run.AssertValid();
            await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", -5);
        }
    }

    [Theory]
    [InlineData("from h in Ok(new Hidden(Id)) from y in Guarded(h, Ok(h)) select y.Id", "FOAM401")]
    [InlineData("from h in Ok(new Hidden(Id)) from y in Ok(h).GuardedLast(h) select y.Id", "FOAM401")]
    // Generated code cannot name the condition.
    [InlineData("from h in Ok(new Hidden(Id)) where IsItem(h) from y in Known(h, Ok(h)) select y.Id", "FOAM407")]
    [InlineData("Ok(new Hidden(Id)).Do(IsItem).Do(WriteKnown<Hidden>).Map(h => h.Id)", "FOAM407")]
    public async Task Generate_Should_RejectTheCall_When_ThePrivateTypeHasNoCheck(string body, string id)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, _) = Run(body, setup, HiddenItem);

            // assert
            Assert.Equal((setup, id), (setup, Assert.Single(await run.AnalyzeAsync()).Id));
        }
    }

    [Theory]
    // The wrapper runs its own condition before the child.
    [InlineData("from p in GetItem(Id) from y in Known(p, IsItem(p).Then(_ => Ok(p with { Id = 3 }))) select y.Id", "FOAM401")]
    [InlineData("GetItem(Id).Do(WriteKnown<Item>).Map(y => y.Id)", "FOAM401")]
    // The condition is on the type of the other value, which the child does not decide.
    [InlineData("from p in GetItem(Id) where IsItem(p) from c in GetCopy(Id) from y in KnownOther(Ok(p with { Id = 3 }), c, p) select y.Id", "FOAM403")]
    public void Generate_Should_RejectTheCall_When_NoCheckCountsForAnOpenCondition(string body, string id)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, _) = Run(body, setup);

            // assert
            Assert.Contains(run.GeneratorDiagnostics, diagnostic => diagnostic.Id == id);
        }
    }

    // C# takes the type argument 'IItem' from the list, and the check is for 'Item'.
    [Fact]
    public async Task Generate_Should_LeaveTheConditionOpen_When_AListAlsoGivesTheTypeParameter()
    {
        const string body =
            "from p in GetItem(Id) where IsItem(p) from y in App.S.KnownAmong(p, new System.Collections.Generic.List<IItem> { p }) select p.Id";
        const string step =
            "public static partial class S { [Step] public partial record KnownAmong<T>([Requires(nameof(T))] T Value, System.Collections.Generic.List<T> Others) { private void Execute() { } } }";
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, _) = Run(body, setup, step);

            // assert
            Assert.Equal((setup, "FOAM407"), (setup, Assert.Single(await run.AnalyzeAsync()).Id));
        }
    }
}
