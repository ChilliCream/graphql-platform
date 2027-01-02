using Microsoft.CodeAnalysis;
using static Microsoft.CodeAnalysis.IncrementalStepRunReason;

namespace Foam.Analyzers.Tests;

public sealed partial class IncrementalTests
{
    private const string GuardedModel = """
        using Foam;
        using static Foam.Flow;

        namespace Model;

        public sealed class Readable;
        public sealed class Writable;
        public sealed record Denied;
        public interface IMarked;
        public record Item(int Id)
        {
            public Item Small(byte value) => this;
            public Alias Small(long value) => new(this);
            public Item Mark(IMarked value) => this;
            public Alias Mark(object value) => new(this);
        }
        // The conversion makes a new item, so a check on the alias says nothing about it.
        public sealed record Alias(Item Source)
        {
            public static implicit operator Item(Alias alias) => new(alias.Source.Id + 100);
        }
        public sealed record Box(Item First);

        public static partial class S
        {
            [Step] public sealed partial record LoadBox(int Id) { private Box Execute() => new(new(Id)); }
            [Step] public sealed partial record CanRead([Ensures<Readable>] Item Item)
            {
                private static bool IsReadable([Proves<Readable>] Item item) => item.Id == 1;

                private IStep<Unit> Execute() => IsReadable(Item) ? Ok() : Error(new Denied());
            }
            [Step] public sealed partial record Read([Requires<Readable>] Item Item) { private string Execute() => "read"; }
        }
        """;

    // The field matters: after one that is no constant, Roslyn's comparison of two files skips every other value.
    private const string SharedHeader = """
        using Foam;
        using static Foam.Flow;
        using static Model.SExtensions;

        namespace Model;

        public static class Counter { public static int Value = 1; }

        """;

    public static TheoryData<string, string, string, string, string, string> DeclarationEdits
    {
        get
        {
            const string ask =
                "from b in LoadBox(Id) let i = b.First from ok in S.Ask(i) where ok ? Ok() : Error(new Denied()) "
                + "from r in Read(i) select r";
            const string itemOfAny = "public static Item Of(object item) => (Item)item; ";
            const string aliasOfAny = "public static Alias Of(object item) => new(new Item(1)); ";
            var rows = new TheoryData<string, string, string, string, string, string>();

            // The value of a constant decides the overload.
            Add(
                "constant",
                Guard("Other.Small(Shared.Zero)"),
                Shared("const int Zero = 0;"),
                Shared("const int Zero = 500;"));
            Add(
                "constant, receiver from a step",
                Guard("b.First.Small(Shared.Zero)"),
                Shared("const int Zero = 0;"),
                Shared("const int Zero = 500;"));
            Add(
                "constant through a constant of the file",
                Guard("Other.Small(Shared.Zero)"),
                Shared("const int Start = 0; public const int Zero = Start;"),
                Shared("const int Start = 500; public const int Zero = Start;"));
            Add(
                "constant through a constant of an unchanged file",
                Guard("Other.Small(Chain.Zero)", "public static class Chain { public const int Zero = Shared.Zero; }"),
                Shared("const int Zero = 0;"),
                Shared("const int Zero = 500;"));
            Add(
                "constant nameof",
                Guard("Other.Small(Shared.Name == \"Item\" ? 0 : 500)"),
                Shared("const string Name = nameof(Item);"),
                Shared("const string Name = nameof(Alias);"));
            Add(
                "constant interpolated text",
                Guard("Other.Small(Shared.Name == \"Item\" ? 0 : 500)"),
                Shared("const string Name = $\"{\"It\"}em\";"),
                Shared("const string Name = $\"{\"It\"}ems\";"));
            Add(
                "enum value",
                Guard("Other.Small((int)Kind.None)"),
                "public enum Kind { None = 0 }",
                "public enum Kind { None = 500 }");
            Add(
                "enum value added",
                Guard("Other.Small((int)Kind.None)"),
                "public enum Kind { None }",
                "public enum Kind { None = 500 }");
            Add(
                "enum value moved to another member",
                Guard("Other.Small((int)Kind.None)"),
                "public enum Kind { None, Many = 500 }",
                "public enum Kind { None = 500, Many }");
            Add(
                "enum members in another order",
                Guard("Other.Small((int)Kind.None)"),
                "public enum Kind { None, Many = 500 }",
                "public enum Kind { Many = 500, None }");

            // Default values.
            Add(
                "optional parameter",
                Guard("Pick.Of(Other)"),
                Pick(aliasOfAny + "public static Item Of(Item item, int count = 0) => item;"),
                Pick(aliasOfAny + "public static Item Of(Item item, int count) => item;"));
            Add(
                "default value of a step input",
                Guard("Other", Leaf("Page(int Size = Shared.Size)", "int", "Size")),
                Shared("const int Size = 10;"),
                Shared("const int Size = 20;"),
                second: "");

            // Attribute arguments and conditions.
            Add(
                "constant answer of Proves",
                Plan(ask, Leaf("Ask([Proves<Readable>(When = Shared.Answer)] Item Item)", "bool", "Item.Id == 1")),
                Shared("const bool Answer = true;"),
                Shared("const bool Answer = false;"));
            Add(
                "answer of Proves",
                Plan(ask),
                Leaf("Ask([Proves<Readable>(When = true)] Item Item)", "bool", "Item.Id == 1"),
                Leaf("Ask([Proves<Readable>(When = false)] Item Item)", "bool", "Item.Id == 1"));
            Add(
                "constant name in Requires",
                Guard(
                    "Other",
                    Leaf("Use<T, P>([Requires(Shared.Fact)] Item Item)", "string", "\"used\""),
                    call: "S.Use<Readable, Writable>(i)"),
                Shared("const string Fact = \"T\";"),
                Shared("const string Fact = \"P\";"),
                second: "FOAM403");
            Add(
                "nameof in Requires",
                Guard("Other", call: "S.Use<Readable, Writable>(i)"),
                Leaf("Use<T, P>([Requires(nameof(T))] Item Item)", "string", "\"used\""),
                Leaf("Use<T, P>([Requires(nameof(P))] Item Item)", "string", "\"used\""),
                second: "FOAM403");
            Add(
                "Proves removed",
                Guard("Other", check: "S.Check(i)"),
                Leaf("Check([Proves<Readable>] Item Item)", "Result<Unit>", "Ok()"),
                Leaf("Check(Item Item)", "Result<Unit>", "Ok()"));
            Add(
                "Ensures removed",
                Guard("Other", check: "S.Check(i)"),
                Leaf("Check([Ensures<Readable>] Item Item)", "IStep<Unit>", "CanRead(Item)"),
                Leaf("Check(Item Item)", "IStep<Unit>", "Ok()"));
            Add(
                "Proves of a method removed",
                Guard("Other", check: "i.IsFirst() ? Ok() : Error(new Denied())"),
                Pick("public static bool IsFirst([Proves<Readable>] this Item item) => item.Id == 1;"),
                Pick("public static bool IsFirst(this Item item) => item.Id == 1;"));
            Add(
                "nameof in Proves of a method",
                Guard("Other", check: "i.Has<Readable, Writable>() ? Ok() : Error(new Denied())"),
                Pick("public static bool Has<T, P>([Proves(nameof(T))] this Item item) => item.Id == 1;"),
                Pick("public static bool Has<T, P>([Proves(nameof(P))] this Item item) => item.Id == 1;"));
            Add(
                "constant priority of an overload",
                Guard("Pick.Of(Other)"),
                Pick(Prioritized(0) + aliasOfAny + "public static Item Of(Item item) => item;"),
                Pick(Prioritized(1) + aliasOfAny + "public static Item Of(Item item) => item;"));

            // The shape of a type or a member.
            Add(
                "base type",
                Guard("new Special(Id)"),
                "public sealed record Special(int Id) : Item(Id);",
                "public sealed record Special(int Id) "
                    + "{ public static implicit operator Item(Special item) => new(item.Id); }");
            Add(
                "interface list",
                Guard("Other.Mark(new Tag())"),
                "public interface IOther; public sealed record Tag : IMarked;",
                "public interface IOther; public sealed record Tag : IOther;");
            Add(
                "added overload",
                Guard("Pick.Of(Other)"),
                Pick(itemOfAny),
                Pick(itemOfAny + "public static Alias Of(Item item) => new(item);"));
            Add(
                "implicit operator",
                Guard("Other.Small(new Number())"),
                "public readonly record struct Number { public static implicit operator byte(Number value) => 0; }",
                "public readonly record struct Number { public static implicit operator long(Number value) => 0; }");
            Add(
                "extension method",
                Guard("Other.Of(1)"),
                Pick("public static Item Of(this Item item, object value) => item;"),
                Pick(
                    "public static Item Of(this Item item, object value) => item; "
                        + "public static Alias Of(this Item item, int value) => new(item);"));
            Add(
                "accessibility",
                Guard("Pick.Of(Other)"),
                Pick(itemOfAny + "private static Alias Of(Item item) => new(item);"),
                Pick(itemOfAny + "public static Alias Of(Item item) => new(item);"));
            Add(
                "constraint",
                Guard("Pick.Of(Other)"),
                Pick(itemOfAny + "public static Alias Of<T>(T item) where T : struct => new(new Item(1));"),
                Pick(itemOfAny + "public static Alias Of<T>(T item) where T : class => new(new Item(1));"));
            // C# reports the authored call and its copy in the generated code.
            Add(
                "nullable annotation",
                Plan("LoadBox(Id).Then(b => S.Show(Pick.Of(b.First)))", Leaf("Show(Item Item)", "string", "\"shown\"")),
                Pick("public static Item Of(Item item) => item;"),
                Pick("public static Item? Of(Item item) => item;"),
                second: "CS8604, CS8604");
            rows.Add(
                "global using static",
                Guard(
                    "Choose(Other)",
                    "public static class First { public static Item Choose(Item item) => item; } "
                        + "public static class Second { public static Alias Choose(Item item) => new(item); }"),
                "global using static App.First;",
                "global using static App.Second;",
                "",
                "FOAM401");
            return rows;

            void Add(string name, string caller, string before, string after, string second = "FOAM401")
                => rows.Add(name, caller, SharedHeader + before, SharedHeader + after, "", second);

            static string Pick(string members) => $"public static class Pick {{ {members} }}";

            static string Leaf(string signature, string result, string body)
                => $"public static partial class S {{ [Step] public sealed partial record {signature} {{ private {result} Execute() => {body}; }} }}";

            static string Prioritized(int priority)
                => $"public const int Priority = {priority}; "
                    + "[System.Runtime.CompilerServices.OverloadResolutionPriority(Priority)] ";
        }
    }

    [Theory]
    [MemberData(nameof(DeclarationEdits))]
    public async Task Generate_Should_EqualAFreshRun_When_ADeclarationInAnotherFileChanges(
        string name,
        string caller,
        string before,
        string after,
        string idsBefore,
        string idsAfter)
    {
        foreach (var (from, to, expected) in new[] { (before, after, idsAfter), (after, before, idsBefore) })
        {
            // arrange
            var test = new CompilationTest(caller);
            test.Add(GuardedModel, "Model.cs");
            test.Add(from, "Shared.cs");
            var original = test.Run(allowAuthoredErrors: true);

            // act
            test.Replace("Shared.cs", to);
            var edited = test.Run(allowAuthoredErrors: true);

            // assert
            Assert.Equal((name, expected), (name, ReadIds(edited)));
            Assert.NotEqual(Describe(original), Describe(edited));
            await AssertFreshParity(test, edited);
        }

        static string ReadIds(RunResult run)
            => string.Join(
                ", ",
                run.GeneratorDiagnostics
                    .Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
                    .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning)
                    .Select(static issue => issue.Id)
                    .Order(StringComparer.Ordinal));

        static string Describe(RunResult run)
            => ReadIds(run) + string.Concat(run.Result.GeneratedSources.Select(static source => source.SourceText));
    }

    [Fact]
    public void Generate_Should_KeepOtherPlans_When_AConstantInAnotherFileChanges()
    {
        // arrange
        var test = new CompilationTest(Guard("Other.Small(Shared.Zero)"));
        test.Add(GuardedModel, "Model.cs");
        test.Add(SharedHeader + Shared("const int Zero = 0;"), "Shared.cs");
        test.Add(Guard("Other").Replace("App", "Unrelated", StringComparison.Ordinal), "Unrelated.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Shared.cs", SharedHeader + Shared("const int Zero = 500;"));
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Equal((1, 1), (run.Count("Foam.Analyze.Root", Modified), run.Count("Foam.Analyze.Root", Cached)));
        Assert.Equal((1, 1), (run.Count("Foam.Root.Sources", Modified), run.Count("Foam.Root.Sources", Cached)));
        Assert.Equal(2, run.Count("Foam.Leaf.Sources", Cached));
        Assert.Equal(1, run.Count("Foam.Composition.Sources", Cached));
    }

    [Theory]
    [InlineData("Value = 1", "Value = 2")]
    [InlineData("\"name\"", "\"other\"")]
    [InlineData("=> 3", "=> 4")]
    [InlineData("return 5", "return 6")]
    public void Generate_Should_KeepTheInspection_When_AnEditInAnotherFileCannotChangeBinding(
        string before,
        string after)
    {
        // arrange
        const string shared = SharedHeader + """
            public static class Shared
            {
                public const int Zero = 0;
                public static string Name { get; } = "name";
                public static int Three(int value = 0) => 3;
                public static int Five() { return 5; }
            }
            """;
        var test = new CompilationTest(Guard("Other.Small(Shared.Zero)"));
        test.Add(GuardedModel, "Model.cs");
        test.Add(shared, "Shared.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Shared.cs", shared.Replace(before, after, StringComparison.Ordinal));
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(1, run.Count("Foam.InspectionCache", Cached));
        Assert.Equal(1, run.Count("Foam.Root.PlanNodeSemantics", Cached));
        Assert.Equal(1, run.Count("Foam.Root.Sources", Cached));
    }

    private static string Shared(string member) => $"public static class Shared {{ public {member} }}";

    // Checks the value and passes it to a step that needs the check.
    private static string Guard(
        string value,
        string declarations = "",
        string check = "CanRead(i)",
        string call = "Read(i)")
        => Plan($"from b in LoadBox(Id) let i = {value} where {check} from r in {call} select r", declarations);

    private static string Plan(string plan, string declarations = "")
        => $$"""
            using Foam;
            using Model;
            using static Foam.Flow;
            using static Model.SExtensions;

            namespace App;

            [Step] public sealed partial record Run(int Id, Item Other)
            {
                private IStep<string> Execute() => {{plan}};
            }
            {{declarations}}
            """;
}
