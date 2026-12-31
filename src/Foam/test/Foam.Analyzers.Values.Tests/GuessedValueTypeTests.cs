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
        using System;
        using System.Collections.Generic;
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

        public abstract record Query;

        public static partial class S
        {
            [Step] public partial record Load(int Id) { private int Execute() => Id; }
            [Step] public partial record Count(int Id) : Query { private int Execute() => Id; }
            [Step] public partial record Deny(int Id)
            {
                private Result<string> Execute() => Id < 0 ? Error(new Denied(Id)) : Ok("d" + Id);
            }
            [Step] public partial record GetErrors { private List<S.Deny.Error> Execute() => [new Denied(1)]; }
            [Step] public partial record Read<T>([Requires(nameof(T))] T Value)
            {
                private string Execute() => typeof(T).Name;
            }
            [Step] public partial record Rename([Requires<Item>] Item Item) { private string Execute() => "r" + Item.Id; }
        }

        // C# selects the last overload of each name once the generated code exists.
        public static class Late
        {
            public static S.Load Step = new(1);
            public static S.Count Counter = new(1);
            public static Item FromStep(object value) => new(8);
            public static Copy FromStep(IStep<int>[] value) => new(9);
            public static Item FromTuple(object value) => new(8);
            public static Copy FromTuple((IStep<int>, int) value) => new(9);
            public static Item FromLambda(Func<object> read) => new(8);
            public static Copy FromLambda(Func<IStep<int>> read) => new(9);
            public static Item FromGeneric(object value, int other) => new(8);
            public static Copy FromGeneric<T>(IStep<T> value, int other) => new(9);
            public static Item FromTyped(object value) => new(8);
            public static Copy FromTyped(IStep<int, Never> value) => new(9);
            public static Item FromDynamic(dynamic value) => new(8);
            public static Copy FromDynamic(IStep<int> value) => new(9);
            public static Item FromBase(object value, int other) => new(8);
            public static Item FromBase(Query value, string other) => new(7);
            public static Copy FromBase(IStep<int> value, int other) => new(9);
            public static Item FromError(object value) => new(8);
            public static Copy FromError(S.Deny.Error value) => new(9);
            public static int Size(object value) => 1;
            public static long Size(S.Deny.Error value) => 2;
            public static string Text(object value) => "ab";
            public static ReadOnlySpan<char> Text(S.Deny.Error value) => "abc";
            public static bool Flag(object value) => false;
            public static Flag Flag(S.Deny.Error value) => new(true);
            public static string Kind<T>(T value) => typeof(T).Name + value;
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

    // C# marks a 'dynamic' parameter with an attribute of this assembly.
    private static readonly MetadataReference s_dynamic = MetadataReference.CreateFromFile(
        typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location);

    [Theory]
    [InlineData("Ok({V}).Map(i => Late.Name(i))", "Late.FromStep(new[] { Late.Step })")]
    [InlineData("Ok({V}).Map(i => Late.Name(i))", "Late.FromTuple((Late.Step, 1))")]
    [InlineData("Ok({V}).Map(i => Late.Name(i))", "Late.FromLambda(() => Late.Step)")]
    [InlineData("Load(Id).Map(i => {V}).Map(i => Late.Name(i))", "Late.FromGeneric(Late.Step, i)")]
    [InlineData("Ok({V}).Map(i => Late.Name(i))", "Late.FromTyped(Late.Step)")]
    [InlineData("Ok({V}).Map(i => Late.Name(i))", "Late.FromDynamic(Late.Step)")]
    [InlineData("Load(Id).Map(i => {V}).Map(i => Late.Name(i))", "Late.FromBase(Late.Counter, i)")]
    [InlineData("from i in Load(Id) let c = {V} select Late.Name(c)", "Late.FromBase(Late.Counter, i)")]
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

    // The plan cannot return a 'long' as the 'int' that Foam read.
    [Theory]
    [InlineData("Load(Id).Map(i => {V}).Map(s => Late.Kind(s))")]
    [InlineData("from i in Load(Id) let s = {V} from r in Deny(i) select r + Late.Kind(s)")]
    public async Task Analyze_Should_RejectTheValue_When_ItsFinalTypeDoesNotConvert(string plan)
    {
        // arrange
        const string value = "Late.Size(new Denied(1))";

        // act
        var guessed = Run(plan.Replace("{V}", value, StringComparison.Ordinal), isReferenced: false);

        // assert
        await AssertRejectsTheValueAsync(guessed.Run, value, "long", "int");
        await AssertSameAsync(plan.Replace("{V}", value, StringComparison.Ordinal), isReferenced: true);
        foreach (var type in new[] { "long", "int" })
        {
            foreach (var isReferenced in new[] { false, true })
            {
                await AssertSameAsync(plan.Replace("{V}", $"({type}){value}", StringComparison.Ordinal), isReferenced);
            }
        }
    }

    // The type of the value selects the method, and only the one for an 'int' proves 'Item'. No step proves it.
    [Fact]
    public async Task Analyze_Should_RejectTheValue_When_ItsFinalTypeSelectsAMethodWithoutTheCheck()
    {
        // arrange
        const string value = "Late.Size(new Denied(1))";
        const string plan =
            "from i in Ok(new Item(Id)) let s = {V} from r in Checks.Fits(i, s) "
            + "? Rename(i) : (IStep<string>)Deny(-1) select r";

        // act
        var guessed = Run(plan.Replace("{V}", value, StringComparison.Ordinal), isReferenced: false);

        // assert
        await AssertRejectsTheValueAsync(guessed.Run, value, "long", "int");
        foreach (var isReferenced in new[] { false, true })
        {
            var (run, _) = Run(plan.Replace("{V}", "(long)" + value, StringComparison.Ordinal), isReferenced);
            Assert.Equal("FOAM403", Assert.Single(await run.AnalyzeAsync()).Id);
            await AssertSameAsync(plan.Replace("{V}", "(int)" + value, StringComparison.Ordinal), isReferenced);
        }
    }

    [Fact]
    public async Task Analyze_Should_ReportTheVariable_When_TheGeneratedErrorMakesItARefStruct()
    {
        // act
        var (run, _) = Run(
            "Late.Text(new Denied(1)) is var x && x.Length > 0 ? Deny(x.Length) : Deny(0)",
            isReferenced: false);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", "x"), (issue.Id, ReadSource(run, issue)));
        Assert.Contains(
            "cannot compose the branch that reads 'x'. 'x' has the type 'System.ReadOnlySpan<char>'. Foam did not see "
                + "this ref struct before the generated code existed, and a branch cannot take one. Compute what the "
                + "branch needs with 'Map' first, and cast the result to its type. See ",
            issue.GetMessage(),
            StringComparison.Ordinal);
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
    [InlineData("Load(Id).Map(i => (int)(Late.Text(new Denied(1)) is var x ? x.Length : 0)).Then(n => Deny(n))")]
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

    // The list of a step holds the errors that Foam generates.
    [Theory]
    [InlineData("ForEach(new[] { Id }, i => Deny(\"x\")).Map(r => string.Join(\",\", r))")]
    [InlineData("from e in GetErrors() from r in ForEach(e, i => Deny(\"x\")) select string.Join(\",\", r)")]
    public async Task Analyze_Should_LeaveTheErrorToCSharp_When_TheBodyOfALoopDoesNotCompile(string plan)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var (run, _) = Run(plan, isReferenced);

            // assert
            Assert.Empty(run.GeneratorDiagnostics);
            Assert.Empty(await run.AnalyzeAsync());
            Assert.Contains(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                static issue => issue.Id == "CS1503");
        }
    }

    private static async Task AssertRejectsTheValueAsync(
        RunResult run,
        string value,
        string type = "Shop.Copy",
        string planned = "Shop.Item")
    {
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", value), (issue.Id, ReadSource(run, issue)));
        Assert.Contains(
            $"The value has the type '{type}', but Foam read it as '{planned}' before the generated code existed. "
                + $"Cast the value to '{type}', or to '{planned}' to keep the type that Foam read.",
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
            using static Shop.SExtensions;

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
        test.AddReference(s_dynamic);
        if (!isReferenced)
        {
            test.Add(Steps, "Shop.cs");
        }
        return (test.Run(allowAuthoredErrors: true), library);
    }

    private static byte[] Emit()
    {
        var run = new CompilationTest(Steps, "Shop", s_dynamic).Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return image.ToArray();
    }
}
