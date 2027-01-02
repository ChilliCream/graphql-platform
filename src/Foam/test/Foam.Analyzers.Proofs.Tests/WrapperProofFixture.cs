using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A wrapper takes a value and a child step of one type parameter, and the value has a condition. The child decides the
/// type that the wrapper receives the value as, so a check of the value counts only when that type is certain. A guarded
/// step throws when it receives another object than the checked one, or when it runs after the check denied the value.
/// </summary>
internal static class WrapperProofFixture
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
        using static Lib.SExtensions;
        namespace Lib;
        public static partial class S
        {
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
        }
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
            public static S.LocalBox Loader = new(1);
            public static Item Take(object value) => new(9);
            public static Copy Take(IStep<Box> step) => new(9);
            public static Item TakeAll(object value) => new(9);
            public static Copy TakeAll(IStep<Box>[] steps) => new(9);
            public static Item Same(object value) => new(9);
            public static Copy Same(IStep<int> step) => new(9);
        }
        public static partial class S
        {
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
        }
        """;

    internal const string HiddenItem = "partial record Caller { private sealed record Hidden(int Id) : Item(Id); }";

    private static readonly Lazy<byte[]> s_leaves = new(static () => Emit(Leaves));

    private static readonly Lazy<byte[]> s_wrappers = new(static () => Emit(Wrappers));

    private static readonly Lazy<byte[]> s_all = new(static () => Emit(Wrappers, Leaves));

    internal enum Setup
    {
        Local,
        ReferencedLeaves,
        ReferencedWrapper,
        ReferencedSteps
    }

    internal static async Task AssertPassesCheckedObjectAsync(string body)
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

    // The call that needs the check. The position is that of the unchecked value in the call.
    internal static bool IsMissingCheck(RunResult run, Diagnostic diagnostic, string call)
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

    internal static (RunResult Run, byte[]? Library) Run(string body, Setup setup, string steps = "")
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
            using static Lib.SExtensions;
            using static Leaves.SExtensions;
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
