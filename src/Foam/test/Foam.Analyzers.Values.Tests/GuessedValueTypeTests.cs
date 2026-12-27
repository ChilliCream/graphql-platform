using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Foam generates the interface and the error type of a step after it read the project, and either of them can let C#
/// select another overload. No other generator is involved. The build then fails once, at the value whose type changed.
/// When the steps are in a referenced project, their generated code exists already and Foam reads the final types.
/// </summary>
public sealed class GuessedValueTypeTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;

        namespace Shop;

        public sealed record Denied(int Id);
        public record Item(int Id);
        public sealed record Copy(int Id)
        {
            public static implicit operator Item(Copy copy) => new(copy.Id);
            public static implicit operator Copy(Item item) => new(item.Id);
        }

        [Step] public partial record Load(int Id) { private int Execute() => Id; }
        [Step] public partial record Deny(int Id)
        {
            private Result<string> Execute() => Id < 0 ? Error(new Denied(Id)) : Ok("d" + Id);
        }
        [Step] public partial record Read<T>([Requires(nameof(T))] T Value)
        {
            private string Execute() => typeof(T).Name;
        }
        [Step] public partial record Rename([Requires<Item>] Item Item) { private string Execute() => "r" + Item.Id; }

        // C# selects the second overload of each pair once the generated code exists.
        public static class Late
        {
            public static Load Step = new(1);
            public static Item FromStep(object value) => new(8);
            public static Copy FromStep(IStep<int>[] value) => new(9);
            public static Item FromError(object value) => new(8);
            public static Copy FromError(Deny.Error value) => new(9);
            public static int Size(object value) => 1;
            public static long Size(Deny.Error value) => 2;
            public static bool Flag(object value) => false;
            public static Flag Flag(Deny.Error value) => new(true);
            public static string Name(Item item) => "item" + item.Id;
            public static string Name(Copy copy) => "copy" + copy.Id;
        }
        public sealed record Flag(bool Value)
        {
            public static implicit operator Flag(bool value) => new(value);
            public static Flag operator &(Flag left, Flag right) => right;
            public static bool operator true(Flag flag) => flag.Value;
            public static bool operator false(Flag flag) => !flag.Value;
        }
        public static class Checks
        {
            public static bool IsItem([Proves<Item>] object value) => true;
            public static bool Fits([Proves<Item>] object value, int size) => true;
            public static bool Fits(object value, long size) => true;
        }
        """;

    [Theory]
    [InlineData("Ok({V}).Map(i => Late.Name(i))", "Late.FromStep(new[] { Late.Step })")]
    [InlineData("Ok({V}).Map(i => Late.Name(i))", "Late.FromError(new Denied(1))")]
    [InlineData("Load(Id).Map(i => {V}).Map(i => Late.Name(i))", "Late.FromError(new Denied(1))")]
    [InlineData(
        "from i in Load(Id) let c = {V} from r in Deny(i) select r + Late.Name(c)",
        "Late.FromError(new Denied(1))")]
    public async Task Analyze_Should_RejectTheValue_When_FoamGeneratesTheTypeThatChangesIt(string plan, string value)
    {
        // act
        var guessed = Run(plan.Replace("{V}", value, StringComparison.Ordinal), isReferenced: false);

        // assert
        await AssertRejectsTheValueAsync(guessed.Run, value);
        await AssertSameAsync(plan.Replace("{V}", value, StringComparison.Ordinal), isReferenced: true);
        foreach (var type in new[] { "Copy", "Item" })
        {
            foreach (var isReferenced in new[] { false, true })
            {
                await AssertSameAsync(plan.Replace("{V}", $"({type}){value}", StringComparison.Ordinal), isReferenced);
            }
        }
    }

    // The check proves 'Item', and 'Read' requires the final type of its input, which is 'Copy'.
    [Theory]
    [InlineData(
        "from i in Load(Id) let c = {V} from r in Checks.IsItem(c) ? Read(c) : (IStep<string>)Deny(-1) select r",
        "c")]
    [InlineData("from c in Ok({V}) from r in Checks.IsItem(c) ? Read(c) : (IStep<string>)Deny(-1) select r", "c")]
    [InlineData("WhenAll(Ok({V}), Load(Id)).Then((a, b) => Checks.IsItem(a) ? Read(a) : (IStep<string>)Deny(-1))", "a")]
    public async Task Analyze_Should_RejectTheValue_When_ItsFinalTypeHasNoCheck(string plan, string read)
    {
        // arrange
        const string value = "Late.FromError(new Denied(1))";

        // act
        var guessed = Run(plan.Replace("{V}", value, StringComparison.Ordinal), isReferenced: false);

        // assert
        await AssertRejectsTheValueAsync(guessed.Run, value);
        await AssertRequiresACheckAsync(value, isReferenced: true);
        foreach (var isReferenced in new[] { false, true })
        {
            await AssertRequiresACheckAsync("(Copy)" + value, isReferenced);
            await AssertSameAsync(plan.Replace("{V}", "(Item)" + value, StringComparison.Ordinal), isReferenced);
        }

        async Task AssertRequiresACheckAsync(string authored, bool isReferenced)
        {
            var (run, _) = Run(plan.Replace("{V}", authored, StringComparison.Ordinal), isReferenced);
            var issue = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal(("FOAM403", read), (issue.Id, ReadSource(run, issue)));
        }
    }

    [Theory]
    [InlineData(
        "Late.Size(new Denied(1)) is var x && x > 0 ? Deny((int)x) : Deny(3)",
        "x",
        "The variable has the type 'long', but Foam read it as 'int' before the generated code existed. Cast the value "
            + "that the variable reads to 'long', or declare the variable as 'long'.")]
    [InlineData(
        "Late.Flag(new Denied(1)) ? Deny(1) : Deny(2)",
        "Late.Flag(new Denied(1))",
        "The condition has the type 'Shop.Flag', but Foam read it as 'bool' before the generated code existed. "
            + "'Shop.Flag' has no conversion to 'bool', so write '(x ? true : false)' for an operand 'x' "
            + "of that type.")]
    [InlineData(
        "from i in Ok(new Item(Id)) from r in Checks.IsItem(i) && Late.Flag(new Denied(1)) "
            + "? Rename(i) : (IStep<string>)Deny(-1) select r",
        "Checks.IsItem(i) && Late.Flag(new Denied(1))",
        "C# selects the '&&' of 'Shop.Flag', but Foam read it as the one of 'bool' before the generated code existed. "
            + "The condition can therefore ignore the answer of 'Checks.IsItem(i)'. 'Shop.Flag' has no conversion to "
            + "'bool', so write '(x ? true : false)' for an operand 'x' of that type.")]
    [InlineData(
        "from i in Ok(new Item(Id)) from r in Checks.Fits(i, Late.Size(new Denied(1))) "
            + "? Rename(i) : (IStep<string>)Deny(-1) select r",
        "Checks.Fits",
        "C# selects 'Shop.Checks.Fits(object, long)', whose answer does not prove 'Item' on 'i'. Before the generated "
            + "code existed, C# selected another method. Cast the arguments to the input types of the method that "
            + "declares 'Proves', or call it through its class.")]
    public async Task Analyze_Should_NameNoOtherGenerator_When_FoamGeneratesTheTypeThatChangesTheCode(
        string plan,
        string site,
        string message)
    {
        // act
        var (run, _) = Run(plan, isReferenced: false);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", site), (issue.Id, ReadSource(run, issue)));
        Assert.Contains($" binds to the wrong operation. {message} See ", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(long)Late.Size(new Denied(1)) is var x && x > 0 ? Deny((int)x) : Deny(3)")]
    [InlineData("Late.Size(new Denied(1)) is long x && x > 0 ? Deny((int)x) : Deny(3)")]
    [InlineData("(Late.Flag(new Denied(1)) ? true : false) ? Deny(1) : Deny(2)")]
    [InlineData(
        "from i in Ok(new Item(Id)) from r in Checks.IsItem(i) && (Late.Flag(new Denied(1)) ? true : false) "
            + "? Rename(i) : (IStep<string>)Deny(-1) select r")]
    [InlineData(
        "from i in Ok(new Item(Id)) from r in Checks.Fits(i, (int)Late.Size(new Denied(1))) "
            + "? Rename(i) : (IStep<string>)Deny(-1) select r")]
    // A step that the project implements itself is not a value. The plan returns it as an 'IStep<string>'.
    [InlineData("from r in new Handwritten(1) select r")]
    [InlineData("from a in new Handwritten(Id) from r in new Handwritten(1) select a + r")]
    [InlineData("Id > 1 ? (IStep<string>)new Handwritten(Id) : new Handwritten(2)")]
    [InlineData("new Handwritten(Id)")]
    [InlineData("from i in Load(Id) from r in new Handwritten(i) select r")]
    [InlineData("Load(Id).Then(i => new Handwritten(i)).Map(r => r + \"m\")")]
    [InlineData("Id > 1 ? new Handwritten(Id) : Deny(1)")]
    [InlineData("WhenAll(new Handwritten(Id), Load(Id)).Map((a, b) => a + b)")]
    public async Task Run_Should_GiveTheValueOfCSharp_When_TheTypeOfThePlanIsRight(string plan)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            await AssertSameAsync(plan, isReferenced);
        }
    }

    private static async Task AssertRejectsTheValueAsync(RunResult run, string value)
    {
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", value), (issue.Id, ReadSource(run, issue)));
        Assert.Contains(
            "The value has the type 'Shop.Copy', but Foam read it as 'Shop.Item' before the generated code existed. "
                + "Cast the value to 'Shop.Copy', or to 'Shop.Item' to keep the type that Foam read.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    private static async Task AssertSameAsync(string plan, bool isReferenced)
    {
        var (run, library) = Run(plan, isReferenced);
        Assert.Empty(await run.AnalyzeAsync());
        run.AssertValid();
        foreach (var id in new[] { 1, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Run", id);
        }
    }

    // A diagnostic of a condition has a path and no tree.
    private static string ReadSource(RunResult run, Diagnostic issue)
        => run
            .Input.SyntaxTrees.Single(tree => tree.FilePath == issue.Location.GetLineSpan().Path)
            .GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static (RunResult Run, byte[]? Library) Run(string plan, bool isReferenced)
    {
        var library = isReferenced ? Emit() : null;
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using Shop;
            using static Foam.Flow;
            using static Shop.Steps;

            namespace App;

            public sealed record Handwritten(int Id) : IStep<string>
            {
                private static readonly Plan<Handwritten, string> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, string>(
                        static (ref step, _) => ValueTask.FromResult<Result<string>>(Ok("h" + step.Id)),
                        CallContract.Empty,
                        []));

                IPlan<string> IStep<string>.Plan => s_plan;
            }
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => {{plan}};
            }
            """,
            reference: library is null ? null : MetadataReference.CreateFromImage(library));
        if (!isReferenced)
        {
            test.Add(Steps, "Shop.cs");
        }
        return (test.Run(), library);
    }

    private static byte[] Emit()
    {
        var run = new CompilationTest(Steps, "Shop").Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return image.ToArray();
    }
}
