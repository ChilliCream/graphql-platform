using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A wrapper takes a value and a child step of one type parameter, and the value has a condition. The child decides the
/// type that the wrapper receives the value as, so a check of the value counts only when that type is certain. A guarded
/// step throws when it receives another object than the checked one, or when it runs after the check denied the value.
/// </summary>
public sealed class WrapperProofTests
{
    private const string Model = """
        using System;
        namespace Lib;
        public static class Ran
        {
            private static object? s_checked;
            private static bool s_isAllowed;
            public static bool Check(object value, int id) { s_checked = value; s_isAllowed = id > 0; return s_isAllowed; }
            public static T Use<T>(T value) => s_isAllowed && ReferenceEquals(value, s_checked) ? value : throw new InvalidOperationException("unchecked");
        }
        public sealed record Denied(int Id);
        public sealed class Writable;
        public interface IItem { int Id { get; } }
        public record Item(int Id) : IItem { public Item Choose(int id) => this; }
        public sealed record Project(int Id) : Item(Id);
        public sealed record Copy(int Id)
        {
            public static implicit operator Item(Copy copy) => new(copy.Id);
            public static implicit operator Copy(Item item) => new(item.Id);
        }
        public sealed record Box(Item First);
        public static class ItemExtensions { public static Copy Choose(this Item item, Item other) => new(other.Id); }
        """;

    private const string Wrappers = """
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;
        using static Lib.Steps;
        namespace Lib;
        [Step] public sealed partial record CanWrite([Ensures<Writable>] Item Item) { private static bool IsWritable([Proves<Writable>] Item item) => Ran.Check(item, item.Id); private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Denied(Item.Id)); }
        [Step] public sealed partial record CanWriteAny([Ensures<Writable>] object Value)
        {
            private static bool IsWritable([Proves<Writable>] object value) => Ran.Check(value, value is Item i ? i.Id : 1);
            private IStep<Unit> Execute() => IsWritable(Value) ? Ok() : Error(new Denied(0));
        }
        [Step] public sealed partial record CanWriteAll([Ensures<Writable>] List<Item> Items) { private static bool IsWritable([Proves<Writable>] List<Item> items) => Ran.Check(items, items[0].Id); private IStep<Unit> Execute() => IsWritable(Items) ? Ok() : Error(new Denied(0)); }
        [Step] public partial record IsWritable([Proves<Writable>(When = true)] Item Item) { private bool Execute() => Ran.Check(Item, Item.Id); }
        [Step] public partial record Write([Requires<Writable>] Item Item) { private Item Execute() => Ran.Use(Item); }
        [Step] public partial record WriteAny<T>([Requires<Writable>] T Value) { private void Execute() => Ran.Use(Value); }
        [Step] public partial record WriteKnown<T>([Requires(nameof(T))] T Value) { private void Execute() { } }
        [Step] public partial record Within<T>(IStep<T> Child) { private IStep<T> Execute() => Child.Map(v => v); }
        [Step] public partial record Guarded<T>([Requires<Writable>] T Value, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => Ran.Use(Value)); }
        [Step] public partial record GuardedLast<T>(IStep<T> Next, [Requires<Writable>] T Value) { private IStep<T> Execute() => Next.Map(n => Ran.Use(Value)); }
        [Step] public partial record GuardedMany<T>([Requires<Writable>] List<T> Values, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => Ran.Use(Values)[0]); }
        [Step] public partial record GuardedNext<T>(T Value, [Requires<Writable>] IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => Ran.Use(n)); }
        [Step] public partial record GuardedBoth<T>([Requires<Writable>] T Value, [Requires<Writable>] IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => Ran.Use(Value)); }
        [Step] public partial record Unguarded<T>(T Value, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => Value); }
        [Step] public partial record Known<T>([Requires(nameof(T))] T Value, IStep<T> Next) { private IStep<T> Execute() => Next; }
        [Step] public partial record KnownOther<T, U>(IStep<T> Next, U Other, [Requires(nameof(T)), Requires(nameof(U))] object Value) { private IStep<T> Execute() => Next; }
        [Step] public partial record GuardedTag<T, U>(IStep<T> Next, [Requires<Writable>] U Tag) { private IStep<T> Execute() => Next.Map(n => (n, Ran.Use(Tag)).Item1); }
        [Step] public partial record KnownTag<T, U>(IStep<T> Next, [Requires(nameof(U))] U Tag) { private IStep<T> Execute() => Next; }
        [Step] public partial record Relay<T>([Requires<Writable>] T Value, IStep<T> Next) { [return: Ensures<Writable>] private IStep<T> Execute() => Next.Then(n => Ok(Value)); }
        [Step] public partial record CheckFirst<T>([Ensures<Writable>] T Value, IStep<T> Next) where T : class { private IStep<T> Execute() => CanWriteAny(Value).Then(_ => Next); }
        """;

    private const string Leaves = """
        using System.Collections.Generic;
        using Foam;
        using Lib;
        using static Foam.Flow;
        namespace Leaves;
        // C# chooses the second overload once the step has its interface.
        public static class Shared
        {
            public static LocalBox Loader = new(1);
            public static Item Take(object value) => new(9);
            public static Copy Take(IStep<Box> step) => new(9);
            public static Item TakeAll(object value) => new(9);
            public static Copy TakeAll(IStep<Box>[] steps) => new(9);
            public static Item Same(object value) => new(9);
            public static Copy Same(IStep<int> step) => new(9);
        }
        [Step] public partial record LocalBox(int Id) { private Box Execute() => new(new(Id)); }
        [Step] public partial record GetItem(int Id) { private Item Execute() => new Item(Id); }
        [Step] public partial record GetProject(int Id) { private Project Execute() => new Project(Id); }
        [Step] public partial record GetFace(int Id) { private IItem Execute() => new Item(Id); }
        [Step] public partial record GetCopy(int Id) { private Copy Execute() => new Copy(Id); }
        [Step] public partial record GetBox(int Id) { private Box Execute() => new Box(new Item(Id)); }
        [Step] public partial record GetItems(int Id) { private List<Item> Execute() => new() { new Item(Id) }; }
        [Step] public partial record GetNumber(int Id) { private int Execute() => Id; }
        [Step] public sealed partial record IsItem([Ensures<Item>] Item Item)
        {
            private static bool HasItemType([Proves<Item>] Item item) => true;

            private IStep<Unit> Execute() => HasItemType(Item) ? Flow.Ok() : Flow.Error("unchecked");
        }
        [Step] public sealed partial record IsNumber([Ensures<int>] int Value)
        {
            private static bool HasInt32Type([Proves<int>] int value) => true;

            private IStep<Unit> Execute() => HasInt32Type(Value) ? Flow.Ok() : Flow.Error("unchecked");
        }
        [Step] public partial record Rename(Item Item) { private Item Execute() => new Item(Item.Id); }
        [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
        [Step] public partial record LoadChecked(int Id) { [return: Proves<Writable>] private Result<Item> Execute() { var item = new Item(Id); return Ran.Check(item, Id) ? Ok(item) : Error(new Denied(Id)); } }
        """;

    private const string HiddenItem = "partial record Caller { private sealed record Hidden(int Id) : Item(Id); }";

    private static readonly Lazy<byte[]> s_leaves = new(static () => Emit(Leaves));

    private static readonly Lazy<byte[]> s_wrappers = new(static () => Emit(Wrappers));

    private static readonly Lazy<byte[]> s_all = new(static () => Emit(Wrappers, Leaves));

    public enum Setup
    {
        Local,
        ReferencedLeaves,
        ReferencedWrapper,
        ReferencedSteps
    }

    [Theory]
    // The check before the wrapper.
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetItem(Id))).Map(y => y.Id)")]
    [InlineData("GetProject(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetItem(Id))).Map(y => y.Id)")]
    [InlineData("GetProject(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetFace(Id))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => GuardedLast(GetItem(Id), p)).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => GetItem(Id).GuardedLast(p)).Map(y => y.Id)")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, GetItem(Id)) select y.Id")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetBox(Id).Map(b => b.First))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Within(GetItem(Id)))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Id > 0 ? GetItem(Id) : GetItem(3))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded<Item>(p, GetItem(Id))).Map(y => y.Id)")]
    [InlineData("GetItems(Id).Do(p => CanWriteAll(p)).Then(p => GuardedMany(p, GetItem(Id))).Map(y => y.Id)")]
    [InlineData("LoadChecked(Id).Then(p => Guarded(p, GetItem(Id))).Map(y => y.Id)")]
    // The type of the child is known only once the plan is linked.
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(p))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, GetNumber(Id).Map(_ => p))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(p with { Id = 3 }))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(Id > 3 ? p : p))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(p.Choose(3)))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok((p, 1).Item1))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(new[] { p }[0]))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => GetBox(Id).Then(b => Guarded(p, Ok(b.First)))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Within(Ok(p with { Id = 3 })))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Id > 3 ? Ok(p with { Id = 3 }) : Ok(p))).Map(y => y.Id)")]
    [InlineData("WhenAll(GetItem(Id), Ok(new Item(3))).Then((p, q) => CanWrite(p).Then(_ => Guarded(p, Ok(q with { Id = Id })))).Map(y => y.Id)")]
    [InlineData("ForEach(new[] { Id }, n => GetItem(n)).Then(all => ForEach(all, i => CanWrite(i).Then(_ => Guarded(i, Ok(i with { Id = 3 }))))).Map(y => y[0].Id)")]
    [InlineData("WhenAll(GetItem(Id), GetItem(3)).Then(t => GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(t.Item2)))).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(p => CanWrite(p)).Then(p => Guarded(p, Ok(p!))).Map(y => y.Id)")]
    [InlineData("from p in GetItem(Id) where IsItem(p) from y in Known(p, Ok(p!)) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Ok(p!).GuardedLast(p) select y.Id")]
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
    // The checked value comes last.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Ok(p with { Id = 3 }).GuardedLast(p) select y.Id")]
    // A method group with its type argument, and the call that it stands for.
    [InlineData("GetItem(Id).Do(CanWrite).Do(WriteAny<Item>).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(CanWrite).Do(WriteAny<IItem>).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(IsItem).Do(WriteKnown<Item>).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(CanWrite).Do(p => WriteAny(p)).Map(y => y.Id)")]
    [InlineData("GetItem(Id).Do(IsItem).Do(p => WriteKnown(p)).Map(y => y.Id)")]
    // The type parameter has a constraint.
    [InlineData("from p in GetItem(Id) from r in CheckFirst(p, Ok(p)) from w in Write(p) select w.Id")]
    [InlineData("from p in GetItem(Id) from r in Ok(p).Within() from s in CheckFirst(r, Give(r)) from w in Write(r) select w.Id")]
    // The pattern turns the 'int?' into an 'int'.
    [InlineData("from n in GetNumber(Id) let m = (int?)n from y in m is { } k ? IsNumber(k).Then(_ => Known(k, Ok(k))) : Ok(0) select y")]
    // No call checks a value here. The step that loads the value proves the fact.
    [InlineData("LoadChecked(Id).Then(p => Guarded(p, Ok(p with { Id = 3 }))).Map(y => y.Id)")]
    // A type argument or a cast in the child states the type that C# would guess.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded<Item>(p, Ok(Shared.Same(Shared.Loader))) select y.Id")]
    [InlineData("from p in GetItem(Id) where CanWrite(p) from y in Guarded(p, Ok((Item)Shared.Take(Shared.Loader))) select y.Id")]
    // The wrapper proves a fact about its result or its value.
    [InlineData("from p in GetItem(Id) where CanWrite(p) from r in Relay(p, GetItem(Id)) from w in Write(r) select w.Id")]
    [InlineData("from p in GetItem(Id) from r in CheckFirst(p, GetItem(Id)) from w in Write(p) select w.Id")]
    [InlineData("from p in GetItem(Id) from r in CheckFirst<Item>(p, Ok(p)) from w in Write(p) select w.Id")]
    // A wrapper in a condition, with and without a guard.
    [InlineData("from p in GetItem(Id) from a in IsWritable(p) from y in a ? (IStep<Item>)Guarded(p, GetItem(Id)) : GetItem(3) select y.Id")]
    [InlineData("from p in GetItem(Id) from y in Id > 0 ? (IStep<Item>)Unguarded(p, GetItem(Id)) : GetItem(3) select y.Id")]
    [InlineData("from p in GetItem(Id) from y in Id > 0 ? Unguarded(p, GetItem(Id)) : Unguarded(p, GetItem(3)) select y.Id")]
    public async Task Generate_Should_PassTheCheckedObject_When_TheValueOfAWrapperIsChecked(string body)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, library) = Run(body, setup);

            // assert
            Assert.Empty(await run.AnalyzeAsync());
            run.AssertValid();
            await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<int>(run.Output, library, "App.Caller", -5);
        }
    }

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
    [InlineData("from h in Ok(new Hidden(Id)) where CanWrite(h) from y in new Guarded<Hidden>(h, Ok(h)) select y.Id")]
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
                "from p in GetItem(Id) where CanWrite(p) from y in Outer(p, GetItem(Id)) from w in Write(p) select w.Id",
                setup,
                "[Step] public partial record " + outer);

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
                "from p in GetItem(Id) where CanWrite(p) from y in Outer(p, GetItem(Id)) select y.Id",
                setup,
                "[Step] public partial record Outer<T>(T Value, IStep<T> Next) { private IStep<T> Execute() => Guarded(Value, Next); }");

            // assert
            var issue = Assert.Single(await run.AnalyzeAsync());
            Assert.True(IsMissingCheck(run, issue, "Guarded(Value, Next)"), issue.ToString());
        }
    }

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
            "from p in GetItem(Id) where IsItem(p) from y in KnownAmong(p, new System.Collections.Generic.List<IItem> { p }) select p.Id";
        const string step =
            "[Step] public partial record KnownAmong<T>([Requires(nameof(T))] T Value, System.Collections.Generic.List<T> Others) { private void Execute() { } }";
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var (run, _) = Run(body, setup, step);

            // assert
            Assert.Equal((setup, "FOAM407"), (setup, Assert.Single(await run.AnalyzeAsync()).Id));
        }
    }

    // The call that needs the check. The position is that of the unchecked value in the call.
    private static bool IsMissingCheck(RunResult run, Diagnostic diagnostic, string call)
    {
        // A diagnostic of a condition has a path and no tree.
        var text = run
            .Input.SyntaxTrees.Single(tree => tree.FilePath == diagnostic.Location.GetLineSpan().Path)
            .ToString();
        var span = diagnostic.Location.SourceSpan;
        var start = text.IndexOf(call, StringComparison.Ordinal);
        return diagnostic.Id == "FOAM401"
            && diagnostic.GetMessage().StartsWith($"'{call}' requires 'Writable'", StringComparison.Ordinal)
            && diagnostic.GetMessage().Contains($"with value '{text[span.Start..span.End]}'", StringComparison.Ordinal)
            && start <= span.Start
            && span.End <= start + call.Length;
    }

    private static (RunResult Run, byte[]? Library) Run(string body, Setup setup, string steps = "")
    {
        var library = setup switch
        {
            Setup.ReferencedLeaves => s_leaves.Value,
            Setup.ReferencedWrapper => s_wrappers.Value,
            Setup.ReferencedSteps => s_all.Value,
            _ => null
        };
        var test = new CompilationTest(
            $$"""
            using System.Linq;
            using Foam;
            using Lib;
            using Leaves;
            using static Foam.Flow;
            using static Lib.Steps;
            using static Leaves.Steps;
            using static App.Steps;
            namespace App;
            [Step] public partial record Caller(int Id) { private IStep<int> Execute() => {{body}}; }
            {{steps}}
            """,
            reference: library is null ? null : MetadataReference.CreateFromImage(library));
        if (setup == Setup.Local)
        {
            test.Add(Model, "Model.cs");
        }
        if (setup is Setup.Local or Setup.ReferencedLeaves)
        {
            test.Add(Wrappers, "Wrappers.cs");
        }
        if (setup is Setup.Local or Setup.ReferencedWrapper)
        {
            test.Add(Leaves, "Leaves.cs");
        }
        return (test.Run(), library);
    }

    private static byte[] Emit(params string[] steps)
    {
        var test = new CompilationTest(Model, "Shared");
        for (var i = 0; i < steps.Length; i++)
        {
            test.Add(steps[i], $"Steps{i}.cs");
        }
        var run = test.Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image).Success);
        return image.ToArray();
    }
}
