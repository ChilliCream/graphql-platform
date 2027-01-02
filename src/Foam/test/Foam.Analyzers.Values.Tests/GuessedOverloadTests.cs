using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# chooses another overload for a step as an argument once the step has its interface. The type of the call then
/// differs from the one that C# knows before the generator runs.
/// </summary>
public sealed class GuessedOverloadTests
{
    private const string Steps = """
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;

        namespace Lib;

        public record Animal(int Id);
        public sealed record Dog(int Id) : Animal(Id);
        public sealed record Copy(int Id);
        public sealed class Writable;
        public static class Get
        {
            public static readonly S.Load Loader = new(1);
            public static string Kind<T>(T value) => typeof(T) + "=" + value;
            public static int Wide(object value) => 1;
            public static long Wide(IStep<int> step) => 2;
            public static long Narrow(object value) => 1;
            public static int Narrow(IStep<int> step) => 2;
            public static int Mix(object value, int other) => 1;
            public static long Mix(IStep<int> step, int other) => 2;
            public static int Pick(object value, int other) => 1;
            public static long Pick(S.Load step, int other) => 2;
            public static int Scale(this object value, int other) => 1;
            public static long Scale(this IStep<int> step, int other) => 2;
            public static T Own<T>(T value, int other) => value;
            public static int Same(object value) => 1;
            public static int Same(IStep<int> step) => 2;
            public static int Text(object value) => 1;
            public static long Text(string value) => 2;
            public static int Exact(object value) => 1;
            public static long Exact(S.Load step) => 2;
            public static int Open<T>(T value) => 1;
            public static long Open(IStep<int> step) => 2;
            public static int Other(object value) => 1;
            public static long Other(IStep<string> step) => 2;
            public static int Weigh(this object value) => 1;
            public static long Weigh(this IStep<int> step) => 2;
            public static Animal Take(object value) => new(9);
            public static Copy Take(IStep<int> step) => new(9);
            public static readonly S.Count Counter = new(1);
            public static long Base(object value) => 1;
            public static int Base(Query step) => 2;
            public static long Role(object value) => 1;
            public static int Role(IQuery step) => 2;
            public static long Convert(object value) => 1;
            public static int Convert(Copy step) => 2;
            public static int OnlyBase(Query step) => 3;
            public static int OnlyRole(this IQuery step) => 3;
            public static Animal TakeBase(object value) => new(9);
            public static Copy TakeBase(Query step) => new(9);
        }
        // Only one overload of each pair checks the value. The step selects the overload, or gives the value its type.
        public static class May
        {
            public static bool LoseBase([Proves<Writable>] object value, object step) => IsAllowed(value);
            public static bool LoseBase(object value, Query step) => true;
            public static bool LoseRole([Proves<Writable>] object value, object step) => IsAllowed(value);
            public static bool LoseRole(object value, IQuery step) => true;
            public static bool LoseConverted([Proves<Writable>] object value, object step) => IsAllowed(value);
            public static bool LoseConverted(object value, Copy step) => true;
            public static bool LoseStep([Proves<Writable>] object value, object step) => IsAllowed(value);
            public static bool LoseStep(object value, IStep<int> step) => true;
            public static bool WinBase(object value, object step) => true;
            public static bool WinBase([Proves<Writable>] object value, Query step) => IsAllowed(value);
            public static bool WinStep(object value, object step) => true;
            public static bool WinStep([Proves<Writable>] object value, IStep<int> step) => IsAllowed(value);
            public static bool Use([Proves<Writable>] Animal value) => IsAllowed(value);
            public static bool Use(Copy value) => true;
            private static bool IsAllowed(object value) => value is Animal { Id: > 0 };
        }
        public abstract record Query;
        public interface IQuery;
        public static partial class S
        {
            [Step] public partial record Count(int Id) : Query, IQuery
            {
                private int Execute() => Id;
                public static implicit operator Copy(Count step) => new(step.Id);
            }
            [Step] public partial record Load(int Id) { private int Execute() => Id; }
            [Step] public partial record GetDog(int Id) { private Dog Execute() => new(Id); }
            [Step] public partial record Keep<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Second<T>(T First, T Other) { private T Execute() => Other; }
            [Step] public partial record Both<T>(T First, T Other) { private T[] Execute() => [First, Other]; }
            [Step] public partial record Later<T>(T First, T Other)
            {
                private async Task<T> Execute() { await Task.Yield(); return Other; }
            }
            [Step] public partial record Tag<T, U>(IStep<T> Next, U Data) { private IStep<T> Execute() => Next; }
            [Step] public partial record Lead<T>(T Value, IStep<T> Next) { private IStep<T> Execute() => Next.Map(_ => Value); }
            [Step] public sealed partial record Allow([Ensures<Writable>] object Value) { private static bool IsWritable([Proves<Writable>] object value) => true; private IStep<Unit> Execute() => IsWritable(Value) ? Ok() : Error("unchecked"); }
            [Step] public partial record Write<T>([Requires<Writable>] T Value) { private T Execute() => Value; }
        }
        """;

    private const string Wrappers = """
        using Foam;

        namespace Far;

        public static partial class S
        {
            [Step] public partial record Pass<T>(IStep<T> Next) { private IStep<T> Execute() => Next; }
            [Step] public partial record Tagged<T, U>(IStep<T> Next, U Tag) { private IStep<T> Execute() => Next; }
        }
        """;

    [Theory]
    [InlineData("Ok(Get.Wide(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Ok(Get.Narrow(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => Get.Wide(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => Get.Narrow(new S.Load(n))).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => n + Get.Narrow(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => (n, Get.Narrow(Get.Loader))).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => Id > 0 ? Get.Narrow(Get.Loader) : 7).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => Get.Loader.Weigh()).Map(y => Get.Kind(y))")]
    [InlineData("from n in Load(Id) let c = Get.Wide(Get.Loader) select Get.Kind(c)")]
    [InlineData("from n in Load(Id) let c = Get.Take(Get.Loader) select Get.Kind(c)")]
    [InlineData("from d in GetDog(Id) from c in Ok(Get.Take(Get.Loader)) select Get.Kind(c)")]
    [InlineData("from d in GetDog(Id) from y in Keep<(Dog, long)>((d, Get.Wide(Get.Loader))) select Get.Kind(y)")]
    [InlineData("from d in GetDog(Id) from y in Lead((d, Get.Narrow(Get.Loader)), Ok((d, 1L))) select Get.Kind(y)")]
    [InlineData("from d in GetDog(Id) from y in Lead((d, Get.Narrow(Get.Loader)), Ok((d, 1))) select Get.Kind(y)")]
    [InlineData("from d in GetDog(Id) from y in Lead((d, Get.Wide(Get.Loader)), Ok((d, 1L))) select Get.Kind(y)")]
    [InlineData("Load(Id).Map(n => { var c = Get.Narrow(Get.Loader); return (n, c); }).Map(y => Get.Kind(y))")]
    [InlineData("from d in GetDog(Id) from y in Keep((d, Get.Wide(Get.Loader))) select Get.Kind(y)")]
    [InlineData("from d in GetDog(Id) from y in Keep(d.Id + Get.Wide(Get.Loader)) select Get.Kind(y)")]
    [InlineData("from d in GetDog(Id) from y in Tag(Load(Id), (d, Get.Wide(Get.Loader))) select Get.Kind(y)")]
    [InlineData("Load(Id).Map(n => Get.Mix(Get.Loader, n)).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => Get.Loader.Scale(n)).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => Get.Pick(Get.Loader, n)).Map(y => Get.Kind(y))")]
    [InlineData("from n in Load(Id) let c = Get.Mix(Get.Loader, n) select Get.Kind(c)")]
    public Task Generate_Should_UseTheOverloadForTheStep_When_ThePlanTakesItsValue(string body)
        => AssertSameAsync(body);

    [Theory]
    [InlineData("Keep(Get.Same(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Keep(Get.Text(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Keep(Get.Exact(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Keep(Get.Open(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Keep(Get.Other(Get.Loader)).Map(y => Get.Kind(y))")]
    [InlineData("Keep((Get.Loader, 1)).Map(y => Get.Kind(y))")]
    [InlineData("Keep(Get.Loader.ToString()).Map(y => Get.Kind(y))")]
    // C# infers the type of the step itself for a type parameter, not its interface.
    [InlineData("Load(Id).Map(n => Get.Own(Get.Loader, n)).Map(y => Get.Kind(y))")]
    [InlineData("from n in Load(Id) let s = Get.Own(Get.Loader, n) select Get.Kind(s)")]
    [InlineData("from d in GetDog(Id) from y in Keep((d, Get.Exact(Get.Loader))) select Get.Kind(y)")]
    [InlineData("from d in GetDog(Id) from y in Tag(Load(Id), (d, Get.Text(Get.Loader))) select Get.Kind(y)")]
    public Task Generate_Should_InferTheTypeArgument_When_TheStepSelectsNoOtherType(string body)
        => AssertSameAsync(body);

    // The step fits these parameters before it has its interface, and C# still selects them afterwards.
    [Theory]
    [InlineData("Ok(Get.Base(Get.Counter)).Map(y => Get.Kind(y))")]
    [InlineData("Ok(Get.Role(Get.Counter)).Map(y => Get.Kind(y))")]
    [InlineData("Ok(Get.Convert(Get.Counter)).Map(y => Get.Kind(y))")]
    [InlineData("Keep(Get.Base(Get.Counter)).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => n + Get.OnlyBase(Get.Counter)).Map(y => Get.Kind(y))")]
    [InlineData("Load(Id).Map(n => n + Get.Counter.OnlyRole()).Map(y => Get.Kind(y))")]
    [InlineData("from n in Load(Id) let c = Get.Role(Get.Counter) select Get.Kind(c)")]
    public Task Generate_Should_KeepTheOverload_When_ItTakesATypeThatTheStepHasWithoutGeneration(string body)
        => AssertSameAsync(body);

    [Theory]
    [InlineData("Keep(Get.Wide(Get.Loader))")]
    [InlineData("Keep(Get.Narrow(Get.Loader))")]
    [InlineData("Keep(Get.Loader.Weigh())")]
    [InlineData("Second((d, 1), (d, Get.Wide(Get.Loader)))")]
    [InlineData("Tag(Load(Id), Get.Wide(Get.Loader))")]
    [InlineData("Load(Id).Tag(Get.Wide(Get.Loader))")]
    public Task Generate_Should_AskForTheTypeArguments_When_TheStepSelectsAnotherType(string call)
        => AssertAsksForTypeArgumentsAsync(call);

    [Theory]
    [InlineData("Second((d.Id, \"q\"), (1L, \"z\"))")]
    [InlineData("Second((1L, \"z\"), (d.Id, \"q\"))")]
    [InlineData("Second((d.Id, \"q\"), default((long, string)))")]
    [InlineData("Second((d, 1), (new Animal(2), 1))")]
    [InlineData("Second(new[] { d }, new[] { new Animal(2) })")]
    [InlineData("Both((d.Id, \"q\"), (1L, \"z\"))")]
    [InlineData("Later((d.Id, \"q\"), (1L, \"z\"))")]
    public Task Generate_Should_AskForTheTypeArguments_When_TheValueOfAStepConverts(string call)
        => AssertAsksForTypeArgumentsAsync(call);

    [Fact]
    public Task Generate_Should_AskForTheTypeArguments_When_ALoopReadsAnItemWithAnotherType()
        => AssertAsksForTypeArgumentsAsync("ForEach(new[] { Get.Narrow(Get.Loader) }, i => Keep(i))", "Keep(i)");

    [Theory]
    [InlineData("Second<(long, string)>((d.Id, \"q\"), (1L, \"z\"))")]
    [InlineData("Second((d.Id, \"q\"), (2, \"z\"))")]
    [InlineData("Keep<long>(Get.Wide(Get.Loader))")]
    public Task Generate_Should_RunTheStep_When_TheTypeArgumentsAreClear(string call)
        => AssertSameAsync($"from d in GetDog(Id) from y in {call} select Get.Kind(y)");

    // C# binds the factory of a referenced wrapper to the type that it guesses for the child.
    [Theory]
    [InlineData("Far.S.Pass(S.Load(Id).Map(n => Get.Narrow(Get.Loader)))")]
    [InlineData("Far.S.Pass(S.Load(Id).Map(n => Get.Take(Get.Loader)))")]
    [InlineData("Far.S.Tagged(S.Load(Id).Map(n => Get.Narrow(Get.Loader)), \"t\")")]
    public async Task Generate_Should_AskForTheTypeArguments_When_AReferencedWrapperTakesAnotherType(string call)
    {
        // act
        var (run, _) = StepPlacement.Run(Wrappers, ComposeWithSteps(call), isReferenced: true);

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        var text = issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(("FOAM206", call), (issue.Id, text.ToString(issue.Location.SourceSpan)));
        Assert.Contains("Specify the type arguments explicitly: ", issue.GetMessage(), StringComparison.Ordinal);
        AssertNoGeneratedErrors(run);
    }

    [Theory]
    [InlineData("Far.S.Pass<int>(S.Load(Id).Map(n => Get.Narrow(Get.Loader)))")]
    [InlineData("Far.S.Pass<Copy>(S.Load(Id).Map(n => Get.Take(Get.Loader)))")]
    [InlineData("Far.S.Tagged<int, string>(S.Load(Id).Map(n => Get.Narrow(Get.Loader)), \"t\")")]
    [InlineData("Far.S.Pass(S.Load(Id).Map(n => Get.Same(Get.Loader)))")]
    [InlineData("Far.S.Pass(S.Load(Id).Map(n => (A: n, B: Get.Same(Get.Loader))))")]
    public Task Generate_Should_RunTheReferencedWrapper_When_TheTypeOfTheChildIsClear(string call)
        => StepPlacement.AssertSameAsync<string>(
            Wrappers, ComposeWithSteps(call), isReferenced: true, "Lib.Caller", 5, -5);

    // The check is for the value that C# sees before the steps exist, so it must not allow the write.
    [Theory]
    [InlineData("from d in GetDog(Id) from g in Keep((d, Get.Take(Get.Loader))) where Allow(g) from z in Write(g) select 1")]
    [InlineData("from d in GetDog(Id) from g in Second((d, 1), (new Animal(2), 1)) from z in Write(g) select 1")]
    [InlineData("from d in GetDog(Id) let g = Get.Take(Get.Loader) from z in Write(g) select 1")]
    public async Task Generate_Should_RejectTheWrite_When_TheTypeOfTheValueIsAGuess(string body)
    {
        // act
        var (run, _) = StepPlacement.Run(Steps, Compose("int", body), isReferenced: false);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Contains(diagnostics, static issue => issue.Id == "FOAM401");
        AssertNoGeneratedErrors(run);
    }

    [Theory]
    [InlineData("May.LoseBase(d, Get.Counter)")]
    [InlineData("May.LoseBase(step: Get.Counter, value: d)")]
    [InlineData("May.LoseRole(d, Get.Counter)")]
    [InlineData("May.LoseConverted(d, Get.Counter)")]
    [InlineData("May.LoseStep(d, Get.Counter)")]
    [InlineData("May.LoseStep(d, new S.Count(d.Id))")]
    [InlineData("May.WinBase(d, (object)Get.Counter)")]
    [InlineData("May.WinStep(d, (object)Get.Counter)")]
    public Task Generate_Should_RejectTheWrite_When_TheStepSelectsAnOverloadWithoutTheCheck(string check)
        => AssertRejectsTheWriteAsync(
            $"from d in GetDog(Id) from z in {check} ? (IStep<Dog>)Write(d) : Keep(d) select 1");

    [Theory]
    [InlineData("Ok(Get.TakeBase(Get.Counter)).Then(g => May.Use(g) ? (IStep<int>)Write(g).Map(_ => 1) : Ok(1))")]
    [InlineData("from n in Load(Id) let g = Get.TakeBase(Get.Counter) from z in May.Use(g) ? Write(g).Map(_ => 1) : Ok(1) select z")]
    public Task Generate_Should_RejectTheWrite_When_TheTypeFromTheStepSelectsAnOverloadWithoutTheCheck(string body)
        => AssertRejectsTheWriteAsync(body);

    [Theory]
    [InlineData("May.LoseBase(d, (object)Get.Counter)")]
    [InlineData("May.LoseStep(d, (object)Get.Counter)")]
    [InlineData("May.WinBase(d, (Query)Get.Counter)")]
    public Task Generate_Should_RunTheWrite_When_TheCastSelectsTheOverloadWithTheCheck(string check)
        => AssertSameAsync(
            $"from d in GetDog(Id) from z in {check} ? (IStep<Dog>)Write(d) : Keep(d) select Get.Kind(z)");

    private static async Task AssertRejectsTheWriteAsync(string body)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var (run, _) = StepPlacement.Run(Steps, Compose("int", body), isReferenced);

            // assert
            Assert.Equal("FOAM401", Assert.Single(await run.AnalyzeAsync()).Id);
            AssertNoGeneratedErrors(run);
        }
    }

    private static async Task AssertSameAsync(string body)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            await StepPlacement.AssertSameAsync<string>(
                Steps, Compose("string", body), isReferenced, "App.Caller", 5, -5);
        }
    }

    private static async Task AssertAsksForTypeArgumentsAsync(string call, string? rejected = null)
    {
        // act
        var (run, _) = StepPlacement.Run(
            Steps,
            Compose("string", $"from d in GetDog(Id) from y in {call} select Get.Kind(y)"),
            isReferenced: false);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        var text = issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(("FOAM206", rejected ?? call), (issue.Id, text.ToString(issue.Location.SourceSpan)));
        Assert.Contains("Specify the type arguments explicitly: ", issue.GetMessage(), StringComparison.Ordinal);
        AssertNoGeneratedErrors(run);
    }

    private static void AssertNoGeneratedErrors(RunResult run)
        => Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Severity == DiagnosticSeverity.Error);

    private static string ComposeWithSteps(string call)
        => $$"""
            using Far;
            {{Steps}}
            [Step] public partial record Caller(int Id)
            {
                private IStep<string> Execute() => {{call}}.Map(y => Get.Kind(y));
            }
            """;

    private static string Compose(string type, string body)
        => $$"""
            using Foam;
            using Lib;
            using static Foam.Flow;
            using static Lib.SExtensions;

            namespace App;

            [Step] public partial record Caller(int Id) { private IStep<{{type}}> Execute() => {{body}}; }
            """;
}
