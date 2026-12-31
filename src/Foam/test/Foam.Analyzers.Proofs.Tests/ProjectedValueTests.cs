using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Checks that a value computed from the result of a step, such as <c>let i = box.First</c>, is one tracked value, and
/// that a check on it counts for no other value. Each case runs with the steps in the same project, with the loading
/// step in a referenced project and with all steps in referenced projects.
/// </summary>
public sealed partial class ProjectedValueTests
{
    private const string Boxes = """
        using Foam;

        namespace Boxes;

        public sealed record Item(int Id)
        {
            public Item Choose(int id) => new(id);
            public Item Take(object value) => new(Id);
            public Alias Take(IStep<Box> step) => new(Id);
            public Item Scale(byte factor) => this;
            public Alias Scale(long factor) => new(Id);
            public Item[] ScaleAll(byte factor) => [this];
            public Alias[] ScaleAll(long factor) => [new(Id)];
            public Item Swap(Item other) => this;
            public Alias Swap(Alias other) => new(Id);
            public Item Only(Item other) => other;
            public Item Both(object other) => this;
            public Item Both(Item other) => other;
            // C# finds the extension methods below only when it knows the type of the argument.
            public Item Same<T>(T value) where T : struct => this;
            public Item Any(params int[] ids) => this;
            public Item Optional(int count = 0, int item = 0) => this;
            public Item Make(System.Func<int> make) => this;
            public Item[] Many(int id) => [this];
            public Item this[int id] => this;
            public Alias this[Item item] => new(Id);
            public static Item operator +(Item left, int right) => left;
            public static Alias operator +(Item left, Item right) => new(left.Id);
            // C# chooses the second one once the step has its interface.
            public Item With(System.Func<object> make) => this;
            public Alias With(System.Func<IStep<Box>> make) => new(Id);
            public Item Load<T>(long id) => this;
            public Alias Load<T>(int id) where T : IStep<Box> => new(Id);
            public Item Use(System.Delegate use) => this;
            public Alias Use(System.Action<S.LoadBoxClass> use) => new(Id);
        }
        public static class ItemExtensions
        {
            public static Alias Choose(this Item item, Item other) => new(other.Id);
            public static Alias Same(this Item item, Item other) => new(other.Id);
            public static Alias Any(this Item item, params Item[] others) => new(item.Id);
            public static Alias Optional(this Item owner, int count = 0, Item? item = null) => new(owner.Id);
            public static Alias Make(this Item item, System.Func<Item> make) => new(item.Id);
            public static Alias[] Many(this Item item, Item other) => [new(other.Id)];
            public static Item Get(this object source, Item item) => item;
            public static Alias Get<T>(this IStep<T> source, Item item) => new(item.Id);
            public static void Deconstruct(this object source, out Item left, out Item right) => left = right = new(1);
            public static void Deconstruct<T>(this IStep<T> source, out Alias left, out Alias right)
                => left = right = new(1);
            extension(object source)
            {
                public Item Peek(Item item) => item;
                public Item Note => new(1);
                public int Length => 1;
                public Item this[int index] => new(1);
                public static Item Fetch(Item item) => item;
            }
            extension<T>(IStep<T> source)
            {
                public Alias Peek(Item item) => new(item.Id);
                public Alias Note => new(1);
                public int Length => 1;
                public Alias this[int index] => new(1);
                public static Alias Fetch(Item item) => new(item.Id);
            }
        }
        public static class Shared
        {
            public static S.LoadBox Loader = new(1);
            public static void Take(IStep<Box> step) { }
        }
        public static partial class S
        {
            [Step] public sealed partial record LoadBoxClass(int Id)
            {
                private Box Execute() => new(new(Id), new(Id + 10));
            }
        }
        // Each conversion makes a new item.
        public sealed record Alias(int Id)
        {
            public Alias Self => this;
            public static implicit operator Item(Alias alias) => new(alias.Id);
        }
        public sealed record Copy(int Id)
        {
            public static implicit operator Copy(Item item) => new(item.Id);
            public static implicit operator Item(Copy copy) => new(copy.Id);
        }
        public struct Counter
        {
            public int Count;
            public void Reset() => Count = 0;
        }
        public sealed record Box(Item First, Item Second)
        {
            public Item Field = First;
            public Box Inner => new(First, Second);
            public (Item Left, Item Right) Pair => (First, Second);
            public Item? Maybe => First;
            public object Any => First;
            public Item Refuse => First;
            public Alias Alias => new(First.Id);
            public Counter Counter => new() { Count = First.Id };
            public Item this[int index] => index == 0 ? First : Second;
            public Item Pick() => First;
            public int? Number => First.Id;
            public S.LoadBox Loader => new(1);
            public (S.LoadBox Step, Item Item)[] Loads => [(new(1), First)];
            public Item[] One => [First];
            public Alias[] Aliases => [new(First.Id)];
            // These return a new item each time.
            public Item[] NewOne => [new(First.Id)];
            public Item New => new(First.Id);
            public Item Create() => new(First.Id);
            public Item this[string name] => new(First.Id);
        }

        public static partial class S
        {
            [Step] public readonly partial record struct LoadBox(int Id)
            {
                private Box Execute() => new(new(Id), new(Id + 10));
            }
            [Step] public readonly partial record struct LoadReadableBox(int Id)
            {
                [return: Proves<Readable>] private Box Execute() => new(new(Id), new(Id + 10));
            }
        }
        public sealed class Readable;
        """;

    private const string Checks = """
        using Boxes;
        using Foam;
        using static Foam.Flow;

        namespace Checks;

        public static class Ran
        {
            public static string Steps = "";
            public static object? Checked;

            public static bool Check(object value, bool isAllowed)
            {
                Checked = value;
                return isAllowed;
            }
        }
        public sealed record Denied(int Id);

        public static partial class S
        {
            [Step] public sealed partial record CanRead([Ensures<Readable>] Item Item)
            {
                private static bool IsReadable([Proves<Readable>] Item item) => Ran.Check(item, item.Id == 1);

                private IStep<Unit> Execute() => IsReadable(Item) ? Ok() : Error(new Denied(Item.Id));
            }
            [Step] public readonly partial record struct IsReadable([Proves<Readable>(When = true)] Item Item)
            {
                private bool Execute() => Ran.Check(Item, Item.Id == 1);
            }
            [Step] public sealed partial record CanReadAny([Ensures<Readable>] object Value)
            {
                private static bool IsReadable([Proves<Readable>] object value) => Ran.Check(value, value is not Item item || item.Id == 1);

                private IStep<Unit> Execute()
                    => IsReadable(Value) ? Ok() : Error(new Denied(2));
            }
            [Step] public readonly partial record struct Can<T>([Proves(nameof(T))] Item Item)
            {
                private Result<Unit> Execute() => Ran.Check(Item, Item.Id == 1) ? Ok() : Error(new Denied(Item.Id));
            }
            [Step] public readonly partial record struct ReadAny([Requires<Readable>] object Value)
            {
                private string Execute()
                {
                    Ran.Steps += ReferenceEquals(Value, Ran.Checked) ? "Read" : "Read of an unchecked object";
                    return $"read {(Value as Item)?.Id}";
                }
            }
            [Step] public sealed partial record CanCount([Ensures<Readable>] Counter Counter)
            {
                private static bool IsReadable([Proves<Readable>] Counter counter) => counter.Count == 1;

                private IStep<Unit> Execute() => IsReadable(Counter) ? Ok() : Error(new Denied(Counter.Count));
            }
            [Step] public readonly partial record struct Pause
            {
                private async System.Threading.Tasks.ValueTask<Unit> Execute()
                {
                    await System.Threading.Tasks.Task.Yield();
                    return default;
                }
            }
            [Step] public sealed partial record CanReadAll([Ensures<Readable>] Item[] Items)
            {
                private static bool IsReadable([Proves<Readable>] Item[] items) => items[0].Id == 1;

                private IStep<Unit> Execute() => IsReadable(Items) ? Ok() : Error(new Denied(Items[0].Id));
            }
            [Step] public sealed partial record CanNumber([Ensures<Readable>] int? Number)
            {
                private static bool IsReadable([Proves<Readable>] int? number) => number == 1;

                private IStep<Unit> Execute() => IsReadable(Number) ? Ok() : Error(new Denied(2));
            }
            [Step] public readonly partial record struct ReadNumber([Requires<Readable>] int? Number)
            {
                private string Execute() => $"read {Number}";
            }
            [Step] public readonly partial record struct Refuse(int Id)
            {
                private Result<string> Execute() => Error(new Denied(Id));
            }
            [Step] public readonly partial record struct Read([Requires<Readable>] Item Item)
            {
                private string Execute()
                {
                    Ran.Steps += ReferenceEquals(Item, Ran.Checked) ? "Read" : "Read of an unchecked object";
                    return $"read {Item.Id}";
                }
            }
            [Step] public readonly partial record struct ReadBox([Requires<Readable>] Box Box)
            {
                private string Execute() => $"read {Box.First.Id}";
            }
            [Step] public readonly partial record struct ReadCount([Requires<Readable>] Counter Counter)
            {
                private string Execute()
                {
                    Ran.Steps += "Read";
                    return $"read {Counter.Count}";
                }
            }
        }
        """;

    // This step stands next to every case that must fail. It builds, so a broken setup cannot pass as a caught case.
    private const string Control = """

        [Step] public sealed partial record Control(int Id)
        {
            private IStep<string> Execute()
                => from b in LoadBox(Id) let i = (Item)b.First where CanRead(i) from r in Read(i) select r;
        }
        """;

    private const string CheckThenRead = "where CanRead(i) from r in Read(i) select r";
    private const string ThenCheckThenRead = ".Then(i => CanRead(i).Then(_ => Read(i)))";

    private static readonly Lazy<RunResult> s_boxes = new(static () => new CompilationTest(Boxes, "Boxes").Run());
    private static readonly Lazy<RunResult> s_checks = new(static () =>
        new CompilationTest(Checks, "Checks", s_boxes.Value.EmitReference()).Run());

    public enum Setup
    {
        SameProject,
        LoadReferenced,
        AllReferenced
    }

    [Theory]
    [InlineData("from b in LoadBox(Id) let i = b.First " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.Field " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.Inner.First " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b[0] " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.Pick() " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.Pair.Left " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.Maybe! " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.Maybe ?? Other " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = Id < 9 ? b.First : b.Second " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = (Item)b.First " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.First with { Id = Id } " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let c = b.Inner let i = c.First " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.First where CanRead(i) let j = i from r in Read(j) select r")]
    [InlineData("from b in LoadBox(Id) let i = b.First let j = i where CanRead(j) from r in Read(i) select r")]
    [InlineData("from b in LoadBox(Id) let i = b.Any where CanRead((Item)i) from r in Read((Item)i) select r")]
    // A member can have the name of a step.
    [InlineData("from b in LoadBox(Id) let i = b.Refuse " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.Counter where CanCount(i) from r in ReadCount(i) select r")]
    [InlineData(
        "from b in LoadBox(Id) let i = b.First from a in IsReadable(i) "
            + "from r in a ? (IStep<string>)Read(i) : Refuse(2) select r")]
    [InlineData("from b in LoadBox(Id) from i in Ok(b.First) " + CheckThenRead)]
    [InlineData("(from b in LoadBox(Id) select b.First)" + ThenCheckThenRead)]
    [InlineData("LoadBox(Id).Map(b => b.First)" + ThenCheckThenRead)]
    [InlineData("LoadBox(Id).Map(b => b.Inner.Pair.Left)" + ThenCheckThenRead)]
    [InlineData("LoadBox(Id).Then(b => Ok(b.First))" + ThenCheckThenRead)]
    [InlineData("LoadBox(Id).Then(b => Ok(b.First)" + ThenCheckThenRead + ")")]
    [InlineData(
        "LoadBox(Id).Map(b => b.First).Then(i => IsReadable(i).Then(a => a ? (IStep<string>)Read(i) : Refuse(2)))")]
    [InlineData(
        "Id > 9 ? (IStep<string>)new App.Run(Id - 1, Other) : "
            + "from b in LoadBox(Id) let i = b.First " + CheckThenRead)]
    // The member makes a new item each time, so a second read would pass on an unchecked one.
    [InlineData("from b in LoadBox(Id) let i = b.New " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b.Create() " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = b[\"new\"] " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) from i in Ok(b.New) " + CheckThenRead)]
    [InlineData("(from b in LoadBox(Id) select b.New)" + ThenCheckThenRead)]
    [InlineData("LoadBox(Id).Map(b => b.Create())" + ThenCheckThenRead)]
    // A conversion to a base type keeps the item.
    [InlineData("from b in LoadBox(Id) let i = b.New where CanReadAny(i) from r in ReadAny(i) select r")]
    // The only check in the plan proves the fact that its caller names.
    [InlineData("from b in LoadBox(Id) let i = b.First where Can<Readable>(i) from r in Read(i) select r")]
    // The argument cannot change the type of the value.
    [InlineData("from b in LoadBox(Id) let i = Other.Only(b.First) " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = Other.Both(b.First) " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = Other.Choose(b.First.Id) " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = Other.Take((object)Shared.Loader) " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = Other.Choose(Shared.Loader.Id + Id - 1) " + CheckThenRead)]
    // The expression states its type, so the conversion runs once and before the check.
    [InlineData("from b in LoadBox(Id) let i = (Item)Other.Choose(b.First) " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = (Item)Other.Take(Shared.Loader) " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) from i in Ok<Item>(Other.Choose(b.First)) " + CheckThenRead)]
    [InlineData("from b in LoadBox(Id) let i = Id < 9 ? Other.Choose(b.First) : Other " + CheckThenRead)]
    // A group and a loop pass on the types of their items.
    [InlineData("from b in LoadBox(Id) from t in WhenAll(Ok(b.First), Ok(1)) let i = t.Item1 " + CheckThenRead)]
    [InlineData(
        "from b in LoadBox(Id) from l in ForEach(new[] { b.First }, x => Ok(x)) let i = l[0] " + CheckThenRead)]
    public async Task Link_Should_FollowTheCheck_When_TheValueComesFromAMember(string plan)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var outcome = await ExecuteAsync(Caller(plan), setup);

            // assert
            Assert.Equal((setup, "read 1, ran Read", "refused, ran "), (setup, outcome.Allowed, outcome.Denied));
        }
    }

    [Theory]
    // Nothing checks the value.
    [InlineData("from b in LoadBox(Id) let i = b.First from r in Read(i) select r", "i")]
    [InlineData("LoadBox(Id).Map(b => b.First).Then(i => Read(i))", "i")]
    [InlineData("from b in LoadReadableBox(Id) let i = b.First from r in Read(i) select r", "i")]
    // The check covers another value.
    [InlineData(
        "from b in LoadBox(Id) let i = b.First let j = b.Second where CanRead(i) from r in Read(j) select r",
        "j")]
    [InlineData(
        "from b in LoadBox(Id) let i = b.First let j = b.First where CanRead(i) from r in Read(j) select r",
        "j")]
    [InlineData("from b in LoadBox(Id) let i = b.First where CanRead(i) from r in Read(b.First) select r", "b.First")]
    [InlineData("from b in LoadBox(Id) let i = b.First where CanRead(i) from r in ReadBox(b) select r", "b")]
    [InlineData("from b in LoadBox(Id) let i = b.First where CanRead(Other) from r in Read(i) select r", "i")]
    [InlineData("LoadBox(Id).Then(b => Ok(b.First).Do(i => CanRead(i)).Then(_ => Ok(b.Second)).Then(j => Read(j)))", "j")]
    // The checked value is built again.
    [InlineData(
        "from b in LoadBox(Id) let i = b.First where CanRead(i) let j = i with { Id = 5 } from r in Read(j) select r",
        "j")]
    [InlineData(
        "from b in LoadBox(Id) let i = b.First where CanRead(i) let c = b with { First = i } let j = c.First "
            + "from r in Read(j) select r",
        "j")]
    [InlineData(
        "LoadBox(Id).Map(b => b.First).Then(i => CanRead(i).Then(_ => Ok(i with { Id = 5 })).Then(j => Read(j)))",
        "j")]
    // The check does not cover every path.
    [InlineData(
        "from b in LoadBox(Id) let i = b.First from u in Id > 5 ? (IStep<Unit>)CanRead(i) : Ok() "
            + "from r in Read(i) select r",
        "i")]
    [InlineData("from b in LoadBox(Id) let i = b.First from a in IsReadable(i) from r in Read(i) select r", "i")]
    [InlineData(
        "from b in LoadBox(Id) let i = b.First from a in IsReadable(i) "
            + "from r in a ? (IStep<string>)Refuse(2) : Read(i) select r",
        "i")]
    // A conversion gives each call its own item.
    [InlineData("from b in LoadBox(Id) let i = b.Alias " + CheckThenRead, "i")]
    [InlineData("LoadBox(Id).Map(b => b.Alias)" + ThenCheckThenRead, "i")]
    [InlineData(
        "from b in LoadBox(Id) let i = b.Alias let j = (Item)i where CanRead(j) from r in Read((Item)i) select r",
        "(Item)i")]
    // C# selects the extension method and the other overload only when it knows the type of the argument.
    [InlineData("from b in LoadBox(Id) let i = b.First.Choose(b.First) " + CheckThenRead, "i")]
    [InlineData(
        "from b in LoadBox(Id) from r in b.First is { } f "
            + "? (from u in Ok(1) let i = b.First.Choose(f) where CanRead(i) from s in Read(i) select s) : Refuse(2) "
            + "select r",
        "i")]
    [InlineData("from b in LoadBox(Id) let i = b.First.Take(new Boxes.S.LoadBox(1)) " + CheckThenRead, "i")]
    [InlineData("LoadBox(Id).Map(b => b.First.Take(new Boxes.S.LoadBox(1)))" + ThenCheckThenRead, "i")]
    // Only a constant int converts to a byte, and a variable is not a constant.
    [InlineData(
        "from b in LoadBox(Id) let n = b.First.Id let i = b.First.Scale(n) " + CheckThenRead,
        "i")]
    [InlineData(
        "from b in LoadBox(Id) let n = b.First.Id "
            + "from r in ForEach(b.First.ScaleAll(n), i => CanRead(i).Then(_ => Read(i))) select r[0]",
        "i")]
    // Boxing makes a new object for each call.
    [InlineData("from b in LoadBox(Id) let i = b.First.Id where CanReadAny(i) from r in ReadAny(i) select r", "i")]
    // The value has the type Item before and after, and still another item comes out.
    [InlineData(
        "from b in LoadBox(Id) let i = Other.Choose(b.First.Id) where CanRead(i) let j = (Item)(Copy)i "
            + "from r in Read(j) select r",
        "j")]
    public void Link_Should_RequireTheCheck_When_ItCoversAnotherValue(string plan, string argument)
        => AssertError(Caller(plan), "FOAM401", argument);

    // C# binds each expression to a member that returns an Item while the steps are not generated. The code that runs
    // uses another member, which returns an Alias, so the check and the guarded step each get their own item.
    [Theory]
    [InlineData("from b in LoadBox(Id) let i = Other.Choose(b.First) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Other.Same(b.First) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Other.Any(b.First, b.Second) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Other.Optional(item: b.First) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Other.Make(() => b.First) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Other[b.First] " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Other + b.First " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) from i in Ok(Other.Choose(b.First)) " + CheckThenRead, "i")]
    [InlineData("LoadBox(Id).Map(b => Other.Choose(b.First))" + ThenCheckThenRead, "i")]
    [InlineData("(from b in LoadBox(Id) select Other.Choose(b.First))" + ThenCheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let x = Other.Choose(b.First) let i = x.Self " + CheckThenRead, "i")]
    [InlineData(
        "from b in LoadBox(Id) let x = Other.Choose(b.First) where CanRead((Item)x) from r in Read((Item)x) select r",
        "(Item)x")]
    [InlineData(
        "from b in LoadBox(Id) from r in Other.Choose(b.First) is { } f "
            + "? CanRead(f).Then(_ => Read(f)) : Refuse(2) select r",
        "f")]
    [InlineData(
        "from b in LoadBox(Id) from r in Other.Choose(b.First) switch { var f => CanRead(f).Then(_ => Read(f)) } "
            + "select r",
        "f")]
    [InlineData(
        "from b in LoadBox(Id) from r in ForEach(Other.Many(b.First), i => CanRead(i).Then(_ => Read(i))) select r[0]",
        "i")]
    [InlineData(
        "from b in LoadBox(Id) from t in WhenAll(Ok(Other.Choose(b.First)), Ok(1)) let i = t.Item1 " + CheckThenRead,
        "i")]
    // A step in the expression gets its interface when the project is generated.
    [InlineData("from b in LoadBox(Id) let i = Other.Take(Shared.Loader) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Other.With(() => new Boxes.S.LoadBox(1)) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Shared.Loader.Get(b.First) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Shared.Loader.Peek(b.First) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = Other.Use(Shared.Take) " + CheckThenRead, "i")]
    [InlineData("from b in LoadBox(Id) let i = b.First.Load<Boxes.S.LoadBox>(1) " + CheckThenRead, "i")]
    [InlineData("Ok(Other.Load<Boxes.S.LoadBox>(1))" + ThenCheckThenRead, "i")]
    [InlineData("Ok(Other.Take(Shared.Loader))" + ThenCheckThenRead, "i")]
    [InlineData("Other.Take(Shared.Loader) is { } f ? CanRead(f).Then(_ => Read(f)) : Refuse(2)", "f")]
    // The loop has the type that C# guesses for the group.
    [InlineData(
        "from l in ForEach(new[] { 1 }, x => WhenAll(Ok(Other.Take(Shared.Loader)), Ok(x))) let i = l[0].Item1 "
            + CheckThenRead,
        "i")]
    // The plan knows b, but not the other variable in the expression.
    [InlineData(
        "from b in LoadBox(Id) let x = Other.Take(Shared.Loader) let i = b.First.Swap(x) " + CheckThenRead,
        "i")]
    [InlineData(
        "from b in LoadBox(Id) from t in WhenAll(Ok(Other.Take(Shared.Loader)), Ok(1)) let i = b.First.Swap(t.Item1) "
            + CheckThenRead,
        "i")]
    [InlineData(
        "from b in LoadBox(Id) from r in Other.Take(Shared.Loader) is { } f "
            + "? (from u in Ok(1) let i = b.First.Swap(f) where CanRead(i) from s in Read(i) select s) : Refuse(2) "
            + "select r",
        "i")]
    public void Link_Should_RequireTheCheck_When_CSharpOnlyGuessesTheType(string plan, string argument)
        => AssertError(Caller(plan), "FOAM401", argument);

    [Theory]
    [InlineData("CanRead(b.First).Then(_ => Read(b.First))", "FOAM401 b.First, FOAM404 b.First")]
    [InlineData(
        "Ok(b.First).Then(i => CanRead(i).Then(_ => Ok(i = Other)).Then(_ => Read(i)))",
        "FOAM201 i = Other, FOAM401 i")]
    [InlineData(
        "Ok(b.Counter).Then(i => CanCount(i).Then(_ => Ok(i.Count = 5)).Then(_ => ReadCount(i)))",
        "FOAM201 i.Count = 5, FOAM401 i")]
    [InlineData(
        "Ok(b.Counter).Then(i => CanCount(i).Then(_ => Ok(Reset(() => i.Reset()))).Then(_ => ReadCount(i)))",
        "FOAM201 i.Reset(), FOAM401 i")]
    public void Link_Should_RequireTheCheck_When_TheValueIsReadAgainOrWritten(string body, string expected)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var result = CreateTest(
                $$"""
                [Step] public sealed partial record Run(int Id, Item Other)
                {
                    private IStep<string> Execute() => LoadBox(Id).Then(b => {{body}});
                    private static int Reset(System.Action action)
                    {
                        action();
                        return 0;
                    }
                }
                """ + Control,
                setup).Run();

            // assert
            Assert.Equal((setup, expected), (setup, Describe(result)));
        }
    }

    [Theory]
    [InlineData("from b in LoadBox(Id) let i = b.First where CanRead(i) select i")]
    [InlineData("LoadBox(Id).Map(b => b.First).Do(i => CanRead(i))")]
    public async Task Link_Should_KeepThePromise_When_TheResultIsACheckedMember(string plan)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var outcome = await ExecuteAsync(
                Promise(plan) + "\n" + Caller("App.S.Give(Id).Then(i => Read(i))"),
                setup);

            // assert
            Assert.Equal((setup, "read 1, ran Read", "refused, ran "), (setup, outcome.Allowed, outcome.Denied));
        }
    }

    [Theory]
    [InlineData("from b in LoadBox(Id) let i = b.First select i")]
    [InlineData("from b in LoadBox(Id) let i = b.First let j = b.Second where CanRead(i) select j")]
    [InlineData("from b in LoadBox(Id) let i = b.First where CanRead(i) select b.First")]
    [InlineData("LoadBox(Id).Map(b => b.First)")]
    [InlineData(
        "from b in LoadBox(Id) let i = new Item(Id).Choose(b.First) where CanRead(i) from u in Ok<Item>(i) select u")]
    public void Link_Should_RejectThePromise_When_TheResultIsNotTheCheckedValue(string plan)
        => AssertError(Promise(plan), "FOAM402", "Give");

    [Theory]
    // A composition passes on what its call proves, also without a declared promise.
    [InlineData("LoadBox(Id)", "App.S.Verify(i)", false)]
    [InlineData("LoadBox(Id)", "App.S.Verify(i)", true)]
    // The loading step is always local here, also next to a referenced check.
    [InlineData("App.S.LoadLocal(Id)", "CanRead(i)", false)]
    [InlineData("App.S.LoadLocal(Id)", "CanRead(i)", true)]
    [InlineData("App.S.LoadLocal(Id)", "App.S.Verify(i)", true)]
    public async Task Link_Should_FollowTheCheck_When_OnlyOneOfTheStepsIsLocal(string load, string check, bool isCalled)
    {
        // arrange
        var source = $$"""
            public static partial class S
            {
                [Step] public readonly partial record struct LoadLocal(int Id)
                {
                    private Box Execute() => new(new(Id), new(Id + 10));
                }
                [Step] public sealed partial record Verify(Item Item)
                {
                    private IStep<Unit> Execute() => CanRead(Item);
                }
            }
            {{Caller($"from b in {load} let i = b.First where {check} from r in Read(i) select r")}}
            """;
        if (isCalled)
        {
            source += """

                [Step] public sealed partial record Outer(int Id)
                {
                    private IStep<string> Execute() => new App.Run(Id, new(Id));
                }
                """;
        }

        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var outcome = await ExecuteAsync(source, setup);

            // assert
            Assert.Equal((setup, "read 1, ran Read", "refused, ran "), (setup, outcome.Allowed, outcome.Denied));
        }
    }

    [Fact]
    public async Task Link_Should_ReadTheStepThatRuns_When_AReferencedStepHasTheSameName()
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;
            namespace Shared;
            public sealed record Crate(string First);
            public static partial class S
            {
                [Step] public readonly partial record struct LoadBox(object Id) { private Crate Execute() => new(""); }
            }
            """,
            "Shared").Run();

        // act
        var outcome = await ExecuteAsync(
            "using static Shared.SExtensions;",
            Caller("from b in LoadBox(Id) let i = b.First " + CheckThenRead),
            Setup.SameProject,
            library);

        // assert
        Assert.Equal(("read 1, ran Read", "refused, ran "), outcome);
    }

    [Theory]
    [InlineData("")]
    // The composition is linked with its callers when another one calls it.
    [InlineData("""

        [Step] public sealed partial record Outer(int Id)
        {
            private IStep<string> Execute() => new App.Run(Id, new(Id));
        }
        """)]
    public void Link_Should_CheckTheValueAgain_When_OnlyTheTypeOfTheMemberChanges(string caller)
    {
        // arrange
        var test = CreateTest(
            Caller("from b in LoadBox(Id) let i = b.Pick() " + CheckThenRead) + caller,
            Setup.SameProject);

        // act
        var before = test.Run();
        test.Replace(
            "Boxes.cs",
            Boxes.Replace("Item Pick() => First", "Alias Pick() => Alias", StringComparison.Ordinal));
        var changed = test.Run();
        var fresh = test.RunFresh();
        test.Replace("Boxes.cs", Boxes);
        var restored = test.Run();

        // assert
        Assert.Equal(
            ("", "FOAM401 i", "FOAM401 i", ""),
            (Describe(before), Describe(changed), Describe(fresh), Describe(restored)));
    }

    private static string Caller(string plan)
        => $$"""
        [Step] public sealed partial record Run(int Id, Item Other)
        {
            private IStep<string> Execute() => {{plan}};
        }
        """;

    private static string Promise(string plan)
        => $$"""
        public static partial class S
        {
            [Step] public sealed partial record Give(int Id)
            {
                [return: Ensures<Readable>] private IStep<Item> Execute() => {{plan}};
            }
        }
        """;

    private static void AssertError(string source, string id, string text)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var result = CreateTest(source + Control, setup).Run();

            // assert
            Assert.Equal((setup, $"{id} {text}"), (setup, Describe(result)));
            Assert.DoesNotContain(
                result.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                static issue => issue.Severity == DiagnosticSeverity.Error);
        }
    }

    // Lists each diagnostic with the code that it marks.
    private static string Describe(RunResult result)
        => string.Join(
            ", ",
            result.GeneratorDiagnostics
                .Select(issue =>
                    issue.Id
                        + " "
                        + result.Input.SyntaxTrees.Single(tree => tree.FilePath == issue.Location.GetLineSpan().Path)
                            .GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan))
                .Order(StringComparer.Ordinal));

    private static CompilationTest CreateTest(string source, Setup setup, string imports = "")
    {
        var test = new CompilationTest(
            $"""
            using Boxes;
            using Checks;
            using Foam;
            using static Boxes.SExtensions;
            using static Checks.SExtensions;
            using static Foam.Flow;
            {imports}

            namespace App;

            {source}
            """);
        if (setup == Setup.SameProject)
        {
            test.Add(Boxes, "Boxes.cs");
        }
        else
        {
            test.AddReference(s_boxes.Value.EmitReference());
        }
        if (setup == Setup.AllReferenced)
        {
            test.AddReference(s_checks.Value.EmitReference());
        }
        else
        {
            test.Add(Checks, "Checks.cs");
        }
        return test;
    }

    private static Task<(string Allowed, string Denied)> ExecuteAsync(string source, Setup setup)
        => ExecuteAsync(imports: "", source, setup);

    // Item 1 passes the checks and item 2 does not. The compiled method and the walked plan must do the same.
    private static async Task<(string Allowed, string Denied)> ExecuteAsync(
        string imports,
        string source,
        Setup setup,
        params RunResult[] libraries)
    {
        source += """

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<string> Execute(int id)
                {
                    (Ran.Steps, Ran.Checked) = ("", null);
                    var result = await new StepExecutor().ExecuteAsync(new Run(id, new(id))) switch
                    {
                        string text => text,
                        _ => "refused"
                    };
                    var compiled = $"{result}, ran {Ran.Steps}";

                    (Ran.Steps, Ran.Checked) = ("", null);
                    var plan = Run.Plan.RewriteWithoutCompiledMethods();
                    var walk = await StepRuntime.Default.RunAsync(plan, new Run(id, new(id)), default);
                    var walked = $"{(walk.IsOk ? walk.Value : "refused")}, ran {Ran.Steps}";
                    return walked == compiled ? compiled : $"{compiled}, but the walked plan: {walked}";
                }
            }
            """;
        var test = CreateTest(source, setup, imports);
        foreach (var library in libraries)
        {
            test.AddReference(library.EmitReference());
        }
        var run = test.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());

        RunResult[] assemblies = setup switch
        {
            Setup.SameProject => [.. libraries, run],
            Setup.LoadReferenced => [.. libraries, s_boxes.Value, run],
            _ => [.. libraries, s_boxes.Value, s_checks.Value, run]
        };
        var context = new AssemblyLoadContext(nameof(ProjectedValueTests), isCollectible: true);
        try
        {
            var loaded = assemblies.Select(Load).ToArray();
            var probe = loaded[^1].GetType("App.Probe", throwOnError: true)!.GetMethod("Execute")!;
            return (await (Task<string>)probe.Invoke(null, [1])!, await (Task<string>)probe.Invoke(null, [2])!);
        }
        finally
        {
            context.Unload();
        }

        System.Reflection.Assembly Load(RunResult result)
        {
            using var image = new MemoryStream();
            Assert.True(result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }
}
