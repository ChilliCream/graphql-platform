using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The operation after <c>Ok(value)</c> needs the type that C# infers for the call. Before the factories exist, C# has
/// none when the argument reads the value of an earlier step, so the plan infers it.
/// </summary>
public sealed class OkValueTypeTests
{
    // Name shows the type argument, so a converted, boxed or guessed type changes the result.
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using Foam;
        using static Foam.Flow;
        using static SExtensions;

        public class Animal { public string Sound => "none"; }
        public sealed class Dog : Animal { public string Bark => "wuff"; }
        public enum Color { Red, Blue }
        public readonly record struct Point(int X) { public static implicit operator int(Point point) => point.X; }
        public ref struct Lens { public int X; }
        public sealed record Crate(int Size)
        {
            public int? Maybe => Size;
            public int? None => null;
            public string Name => "crate";
            public string? NoName => null;
            public string? Label => "label";
            public object Boxed => Size;
            public dynamic Loose => Size;
            public dynamic[] Looses => new dynamic[] { Size };
            public Point Point => new(Size);
            public Color Color => Color.Blue;
            public Dog Dog => new();
            public Animal Animal => new Dog();
            public int[] Items => new[] { Size, 2 };
            public Lens Lens => new();
            public Span<int> Span => new int[1];
            public Func<int, int> Add => i => i + Size;
            public int Twice(int value) => value * 2;
            public int Over(int value) => 1;
            public string Over(string value) => "";
            public T Same<T>(T value) => value;
            public void Run() { }
            public int Total() => Size;
            public long Count() => Size;
            public string? Text() => null;
        }
        public sealed record Other;
        public sealed record Busy;
        public static class OtherExtensions
        {
            public static double Total(this Other other) => 9;
            public static object Count(this Other other) => 9;
            public static int Text(this Other other) => 9;
        }
        public static class Data
        {
            public static int[] Numbers { get; } = { 1, 2, 3 };
            public static string Name<T>(T value) => typeof(T).Name + "/" + (value is Array items ? items.Length : value);
        }

        public static partial class S
        {
            [Step] public partial record GetCrate(int Id) { private Crate Execute() => new(Id); }
            [Step] public partial record GetInt(int Id) { private int Execute() => Id; }
            [Step] public partial record GetName(int Id) { private string? Execute() => Id > 0 ? "name" : null; }
            [Step] public partial record Show(string Text) { private string Execute() => Text; }
            [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child.Map(v => v); }
        }
        [Step] public partial record Caller(int Id)
        {
            private static int[] Own { get; } = { 1, 2 };
            private int[] Mine => new[] { Id };
            private int? Limit => Id;
            private string? Missing => null;
            private (int Count, string Text) Pair => (Id, "a");
            private IStep<string> Execute() => {BODY};
        }
        """;

    // Every expression runs before Then, before Map and in a query.
    [Theory]
    [InlineData("d.Size")]
    [InlineData("(d.Size)")]
    [InlineData("value: d.Size")]
    [InlineData("d.Size + 1")]
    [InlineData("d.Size + 1L")]
    [InlineData("(short)1 + (short)d.Size")]
    [InlineData("d.Maybe")]
    [InlineData("d.None")]
    [InlineData("d.Maybe ?? 0")]
    [InlineData("d.Name")]
    [InlineData("d.NoName ?? \"none\"")]
    [InlineData("d.Name ?? throw new Exception()")]
    [InlineData("d?.Size")]
    [InlineData("d.Boxed")]
    [InlineData("d.Point")]
    [InlineData("d.Point with { X = 3 }")]
    [InlineData("d.Color")]
    [InlineData("d.Dog")]
    [InlineData("d.Animal")]
    [InlineData("d.Items")]
    [InlineData("d.Size > 0 ? d.Size : 2L")]
    [InlineData("d.Size > 0 ? d.Dog : d.Animal")]
    [InlineData("d.Size > 0 ? (d.Size, 1) : (2, 1)")]
    [InlineData("d.Same(d.Size)")]
    [InlineData("d.Add(4)")]
    [InlineData("d.Items.Select(i => i * 2L).Sum()")]
    [InlineData("(from i in d.Items select i + 1).Sum()")]
    [InlineData("new[] { d.Size, 2 }")]
    [InlineData("new[] { (d.Size, 2L) }")]
    [InlineData("Tuple.Create(d, \"a\").Item2")]
    [InlineData("Tuple.Create(d.Size, \"a\")")]
    [InlineData("KeyValuePair.Create(d.Size, \"a\")")]
    public async Task Generate_Should_UseTheTypeThatCSharpInfers_When_AnOperationFollowsOk(string value)
    {
        await AssertSameAsync($"GetCrate(Id).Then(d => Ok({value})).Then(y => Show(Data.Name(y)))");
        await AssertSameAsync($"GetCrate(Id).Then(d => Ok({value})).Map(y => Data.Name(y))");
        await AssertSameAsync($"from d in GetCrate(Id) from y in Ok({value}) select Data.Name(y)");
    }

    [Theory]
    [InlineData("d.Twice", "y(4)")]
    [InlineData("d.Add", "y(4)")]
    [InlineData("() => d.Size", "y()")]
    [InlineData("(int i) => i + d.Size", "y(4)")]
    [InlineData("() => d.Total()", "y()")]
    [InlineData("d.Looses", "y.Length")]
    [InlineData("d.NoName", "y?.Length ?? 0")]
    [InlineData("d.Same(d.NoName)", "y?.Length ?? 0")]
    public async Task Generate_Should_UseTheTypeThatCSharpInfers_When_TheValueIsADelegateOrNull(
        string value,
        string read)
        => await AssertSameAsync($"GetCrate(Id).Then(d => Ok({value})).Map(y => Data.Name({read}))");

    // An extension method of another type has the name of the called method. C# binds to it before generation.
    [Theory]
    [InlineData("GetCrate(Id).Then(d => Ok(d.Total())).Then(t => Ok(t + 1)).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(Id).Then(d => Ok(d.Count())).Then(t => Ok(t + 1)).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(Id).Then(d => Ok(d.Text())).Then(t => Ok(t?.Length)).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(Id).Then(d => Ok(new[] { d.Size, d.Total() })).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(Id).Then(d => Ok(d.Size + d.Total())).Map(y => Data.Name(y))")]
    [InlineData("Using(GetCrate(Id).Map(d => d.Total()), r => Ok(r + 1), r => Ok()).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(Id).Then(d => d.Total() is var t && t > 0 ? Ok(t + d.Size) : Ok(0)).Map(y => Data.Name(y))")]
    [InlineData("from d in GetCrate(Id) let t = d.Total() from y in Ok(t + d.Size) select Data.Name(y)")]
    public async Task Generate_Should_UseTheTypeOfTheMember_When_CSharpGuessesAnother(string body)
        => await AssertSameAsync(body);

    [Theory]
    [InlineData("Echo(GetCrate(Id).Then(d => Ok(d.Maybe))).Map(y => Data.Name(y))")]
    [InlineData("WhenAll(GetCrate(Id).Then(d => Ok(d.Size)), GetInt(2)).Map((a, b) => Data.Name(a) + b)")]
    [InlineData("GetCrate(Id).Then(d => WhenAll(Ok(d.Size), Ok(d.Maybe))).Map((a, b) => Data.Name(a) + Data.Name(b))")]
    [InlineData("GetCrate(Id).Then(d => d.Size > 9 ? Ok(d.Maybe) : Ok(d.None)).Map(y => Data.Name(y))")]
    [InlineData("(Id > 0 ? GetCrate(Id).Then(d => Ok(d.Size)) : GetInt(2)).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(Id).Then(d => Id switch { 1 => Ok(d.Name), _ => Ok(d.Name + 1) }).Map(y => Data.Name(y))")]
    [InlineData("Using(GetCrate(Id), r => Ok(r.Size), r => Ok()).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(Id).Then(d => Ok(d.Size)).Finally(Ok()).Map(y => Data.Name(y))")]
    [InlineData("Provide(GetCrate(Id).Then(d => Ok(d.Size)), new Other()).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(Id).Do(d => Ok(d.Size)).Map(d => Data.Name(d.Size))")]
    [InlineData("GetCrate(Id).Then(d => ForEach(d.Items, i => Ok(new[] { i, d.Size }))).Map(y => Data.Name(y[1]))")]
    [InlineData("GetCrate(Id).Then(d => GetInt(1).Then(e => Ok(d.Maybe + e))).Map(y => Data.Name(y))")]
    [InlineData("GetName(Id).Then(n => Ok(n + 1)).Then(n => Ok(n.Length)).Map(y => Data.Name(y))")]
    public async Task Generate_Should_PassTheInferredTypeOn_When_AnOperationSurroundsOk(string body)
        => await AssertSameAsync(body);

    // C# knows that the value is an array, but not of what. Every operation around Ok starts with that type.
    [Theory]
    [InlineData("GetInt(1).Then(n => Id > 0 ? Ok(new[] { n }) : Ok(new[] { 2 })).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(n => Id > 9 ? Ok(new[] { 2 }) : Ok(new[] { n, 1 })).Map(y => Data.Name(y))")]
    [InlineData("GetCrate(1).Then(d => Id > 0 ? Ok(new[] { d.Size }) : Ok(new[] { 2 })).Map(y => Data.Name(y))")]
    [InlineData("Using(GetInt(1), r => Ok(new[] { r }), r => Ok()).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(n => Ok(new[] { n })).Finally(Ok()).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(n => Id switch { 5 => Ok(new[] { n }), _ => Ok(new[] { 2 }) }).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(n => n is var m ? Ok(new[] { m }) : Ok(new[] { 2 })).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(n => Provide(Ok(new[] { n }), new Other())).Map(y => Data.Name(y))")]
    [InlineData("from n in GetInt(1) from a in (Id > 0 ? Ok(new[] { n }) : Ok(new[] { 2 })) select Data.Name(a)")]
    [InlineData("GetInt(1).Then(n => n < 0 ? Error(new Busy()) : Ok(new[] { n })).Map(y => Data.Name(y))")]
    [InlineData("GetName(1).Then(n => n is null ? Error(new Busy()) : Ok(new[] { n })).Map(y => Data.Name(y[0]))")]
    [InlineData(
        "(Id > 0 ? GetInt(1).Then(n => Ok(new[] { n })) : GetInt(1).Then(n => Ok(new[] { n, n })))"
            + ".Map(y => Data.Name(y))")]
    [InlineData(
        "GetInt(1).Then(n => Id > 0 ? Ok(new[] { n }) : Ok(new[] { 2 }))"
            + ".Then(a => a.Length > 0 ? Ok(a) : Ok(new[] { 1 })).Map(y => Data.Name(y))")]
    [InlineData("WhenAll(GetInt(1).Then(n => Ok(new[] { n })), GetInt(2)).Map((a, b) => Data.Name(a) + b)")]
    [InlineData(
        "GetInt(1).Then(n => n > 0 ? Error(new Busy()) : Ok(new[] { n }))"
            + ".OrElse(e => Ok(new[] { 1, 2 })).Map(y => Data.Name(y))")]
    [InlineData("Echo(GetInt(1).Then(n => Ok(new[] { n }))).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(n => Ok(new[] { n })).Do(a => Show(a.Length + \"\")).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(n => GetInt(2).Then(m => Ok(new[] { n, m }))).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(n => Ok(new[] { n })).Map(a => a).Map(y => Data.Name(y))")]
    public async Task Generate_Should_PassTheTypeOfTheArrayOn_When_AnOperationSurroundsOk(string body)
        => await AssertSameAsync(body);

    // Other types that C# knows in part.
    [Theory]
    [InlineData("n > 0 ? new[] { n } : null", "y")]
    [InlineData("new[] { new[] { n } }", "y[0]")]
    [InlineData("new[,] { { n, 1 } }", "y[0, 1]")]
    [InlineData("new[] { (n, 2L) }", "y[0].Item2")]
    [InlineData("(new[] { n }, 1)", "y.Item1")]
    [InlineData("new[] { n }.ToList()", "y[0]")]
    [InlineData("new[] { new[] { n } }.ToList()", "y[0]")]
    [InlineData("Tuple.Create(new[] { n }, 1)", "y.Item1")]
    public async Task Generate_Should_PassTheTypeOn_When_CSharpKnowsAPartOfIt(string value, string read)
    {
        await AssertSameAsync($"GetInt(1).Then(n => Id > 0 ? Ok({value}) : Ok({value})).Map(y => Data.Name({read}))");
        await AssertSameAsync($"Using(GetInt(1), n => Ok({value}), n => Ok()).Map(y => Data.Name({read}))");
        await AssertSameAsync($"GetInt(1).Then(n => Ok({value})).Finally(Ok()).Map(y => Data.Name({read}))");
    }

    // The conditions that lead to Ok prove that the value is not null, so the next operation can read it.
    [Theory]
    [InlineData("d.Label != null ? Ok(d.Label) : Ok(\"z\")")]
    [InlineData("d.NoName != null ? Ok(d.NoName) : Ok(\"z\")")]
    [InlineData("d.Label == null ? Ok(\"z\") : Ok(d.Label)")]
    [InlineData("d.Label is null ? Error(new Busy()) : Ok(d.Label)")]
    [InlineData("d.NoName is null ? Error(new Busy()) : Ok(d.NoName)")]
    [InlineData("d.Label is { } ? Ok(d.Label) : Ok(\"z\")")]
    [InlineData("d.Label is not null ? Ok(d.Label) : Ok(\"z\")")]
    [InlineData("Id > 0 && d.Label != null ? Ok(d.Label) : Ok(\"z\")")]
    [InlineData("d.Label != null ? Id > 0 ? Ok(d.Label) : Ok(\"y\") : Ok(\"z\")")]
    [InlineData("d.Label != null ? GetInt(1).Then(i => Ok(d.Label)) : Ok(\"z\")")]
    [InlineData("d.Label switch { not null => Ok(d.Label), _ => Ok(\"z\") }")]
    [InlineData("d.Label switch { null => Error(new Busy()), _ => Ok(d.Label) }")]
    [InlineData("d.Label switch { { } s when s.Length > 9 => Ok(s), null => Ok(\"z\"), _ => Ok(d.Label) }")]
    [InlineData("Id switch { 5 when d.Label != null => Ok(d.Label), _ => Ok(\"z\") }")]
    [InlineData("Id switch { 5 => d.Label != null ? Ok(d.Label) : Ok(\"z\"), _ => Ok(\"y\") }")]
    public async Task Generate_Should_NotWarn_When_AConditionProvesThatTheValueIsNotNull(string choice)
    {
        await AssertSameAsync($"GetCrate(Id).Then(d => {choice}).Map(y => Data.Name(y.Length))");
        await AssertSameAsync($"GetCrate(Id).Then(d => {choice}).Then(y => Show(y.Trim()))");
        await AssertSameAsync($"from d in GetCrate(Id) from y in ({choice}) select Data.Name(y.Length)");
    }

    [Theory]
    [InlineData("d.Label != null ? Ok((d.Label, 1)) : Ok((\"z\", 1))", "y.Item1.Length")]
    [InlineData("d.Label != null ? Ok(new[] { d.Label }) : Ok(new[] { \"z\" })", "y[0].Length")]
    [InlineData("d.Label switch { null => Error(new Busy()), _ => Ok(new[] { d.Label }) }", "y[0].Length")]
    public async Task Generate_Should_NotWarn_When_AConditionProvesThatAPartOfTheValueIsNotNull(
        string choice,
        string read)
        => await AssertSameAsync($"GetCrate(Id).Then(d => {choice}).Map(y => Data.Name({read}))");

    // Beside a result that is not null, C# warns where the other one enters the choice, and takes the value of the
    // choice for not null.
    [Theory]
    [InlineData("Ok(d.Label)", "CS8602", "CS8602")]
    [InlineData("d.Name != null ? Ok(d.Label) : Ok(d.Label)", "CS8602", "CS8602")]
    [InlineData("d.Name != null ? Ok(d.Label) : Ok(\"z\")", "CS8619", null)]
    [InlineData("d.Label != null || Id > 0 ? Ok(d.Label) : Ok(\"z\")", "CS8619", null)]
    [InlineData("Id switch { 5 => Ok(d.Label), _ => Ok(\"z\") }", "CS8619", null)]
    public void Generate_Should_KeepTheWarning_When_NoConditionProvesThatTheValueIsNotNull(
        string choice,
        string authored,
        string? copied)
    {
        // act
        var run = CreateTest($"GetCrate(Id).Then(d => {choice}).Map(y => Data.Name(y.Length))").Run();

        // assert
        var warnings = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
            .ToLookup(diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree), static d => d.Id);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal([authored], warnings[true]);
        Assert.Equal(copied is null ? [] : [copied], warnings[false]);
    }

    [Theory]
    [InlineData("Load(5).Then(d => Ok(d.Size)).Then(y => Load(y)).Map(y => y.Size)")]
    [InlineData("Pass(Load(5).Then(d => Ok(d.Size))).Map(y => y / 1)")]
    [InlineData("from d in Load(5) from y in Ok(d.Sizes) select y[0]")]
    public async Task Generate_Should_UseTheTypeThatCSharpInfers_When_TheStepsAreReferenced(string body)
    {
        // arrange
        using var image = new MemoryStream();
        var library = new CompilationTest(
            """
            using Foam;
            namespace Shared;
            public static partial class S
            {
                [Step] public partial record Load(int Id) { private Item Execute() => new(Id); }
                [Step] public partial record Pass<T>(IStep<T> Child) { private IStep<T> Execute() => Child.Map(v => v); }
            }
            public sealed record Item(int Size) { public int[] Sizes => new[] { Size }; }
            """,
            "Shared").Run();
        Assert.True(library.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Shared.SExtensions;
            [Step] public partial record Read { private IStep<int> Execute() => {{body}}; }
            """,
            reference: MetadataReference.CreateFromImage(image.ToArray()));

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5, image.ToArray());
    }

    [Theory]
    [InlineData("Ok(Own).Map(y => Data.Name(y))")]
    [InlineData("Flow.Ok(Own).Then(y => Show(Data.Name(y)))")]
    [InlineData("Ok(Mine).Map(y => Data.Name(y))")]
    [InlineData("Ok(this.Mine).Map(y => Data.Name(y))")]
    [InlineData("Ok(Id).Map(y => Data.Name(y))")]
    [InlineData("Ok(Limit).Map(y => Data.Name(y))")]
    [InlineData("from y in Ok(Own) select Data.Name(y)")]
    [InlineData("WhenAll(Ok(Own), Ok(Id)).Map((a, b) => Data.Name(a) + Data.Name(b))")]
    [InlineData("Echo(Ok(Own)).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(d => Ok(Mine).Map(y => Data.Name(y) + d))")]
    [InlineData("Ok(Missing).Map(y => Data.Name(y?.Length ?? 0))")]
    [InlineData("Ok(Missing!).Map(y => Data.Name(y + 1))")]
    [InlineData("Ok((Own)).Map(y => Data.Name(y))")]
    [InlineData("Ok(Pair).Map(y => Data.Name(y.Count))")]
    [InlineData("(Id > 9 ? Ok(Own) : Ok(Mine)).Map(y => Data.Name(y))")]
    [InlineData("GetInt(1).Then(Own => Ok(Own)).Map(y => Data.Name(y))")]
    [InlineData("Ok(Data.Numbers).Map(y => Data.Name(y))")]
    [InlineData("Ok(new[] { Id, 2 }).Map(y => Data.Name(y))")]
    [InlineData("Ok(Tuple.Create(Id, Own)).Map(y => Data.Name(y.Item2))")]
    [InlineData("Ok(KeyValuePair.Create(Id, Own)).Map(y => Data.Name(y.Value))")]
    [InlineData("Ok(Id > 0 ? (Id, 1) : (2, 1)).Map(y => Data.Name(y))")]
    public async Task Generate_Should_UseTheTypeOfTheMember_When_OkReadsAMemberOfTheStep(string body)
        => await AssertSameAsync(body);

    // C# has no type for these arguments either, so a type argument is needed with or without Foam.
    [Theory]
    [InlineData("null", "string?")]
    [InlineData("default", "int")]
    [InlineData("new()", "object")]
    [InlineData("[d.Size]", "int[]")]
    [InlineData("i => i + d.Size", "Func<int, int>")]
    [InlineData("d.Over", "Func<int, int>")]
    [InlineData("d.Size > 0 ? d.Size : null", "int?")]
    [InlineData("d.Size switch { 1 => 1, _ => \"a\" }", "object")]
    public async Task Generate_Should_AskForTheTypeArgument_When_TheValueHasNoType(string value, string type)
    {
        AssertRejects($"GetCrate(Id).Then(d => Ok({value})).Map(y => 1).Then(y => Show(Data.Name(y)))", value);
        AssertRejects($"from d in GetCrate(Id) from y in Ok({value}) select Data.Name(y)", value);
        AssertRejects($"WhenAll(GetCrate(Id).Then(d => Ok({value})), GetInt(1)).Map((y, z) => Data.Name(z))", value);
        await AssertSameAsync($"GetCrate(Id).Then(d => Ok<{type}>({value})).Map(y => 1).Then(y => Show(Data.Name(y)))");
    }

    // An error has no value type, and the clause of a query can have none. Neither is the cause.
    [Theory]
    [InlineData("GetCrate(Id).Then(d => d.Size > 9 ? Error(new Busy()) : Ok([d.Size])).Map(y => \"\")", "[d.Size]")]
    [InlineData(
        "GetCrate(Id).Then(d => Id switch { 1 => Error(new Busy()), _ => Ok([d.Size]) }).Then(y => Show(\"\"))",
        "[d.Size]")]
    [InlineData("from d in GetCrate(Id).Then(c => Ok(c.Size)) from y in Ok([d]) select \"\"", "[d]")]
    [InlineData("from c in GetCrate(Id) from d in Ok(c.Size) from y in Ok([d]) select \"\"", "[d]")]
    public void Generate_Should_PointAtTheOkWithoutAType_When_AnotherOperationComesFirst(string body, string value)
        => AssertRejects(body, value);

    // C# finds no common type for the branches and reports the call. The plan takes the type of the first one, so the
    // generated code has an error too.
    [Fact]
    public void Generate_Should_LeaveTheErrorToCSharp_When_TheBranchesHaveNoCommonType()
    {
        // act
        var run = CreateTest("GetCrate(Id).Then(d => Id > 0 ? Ok(d.Size) : Ok(d.Size + 1L)).Map(y => Data.Name(y))")
            .Run(allowAuthoredErrors: true);

        // assert
        var errors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToLookup(diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree), static d => d.Id);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(["CS0411"], errors[true]);
        Assert.Equal(["CS0266"], errors[false]);
    }

    [Theory]
    [InlineData("d.Span", "Span<int>", "for example an array instead of a span.")]
    [InlineData("d.Lens", "Lens", "Pass a value whose type can be a type argument,")]
    [InlineData("d.Run()", "void", "Make this call in a step whose 'Execute' returns 'void', and compose that step.")]
    public void Generate_Should_NameTheType_When_NoResultCanHoldTheValue(string value, string type, string advice)
    {
        // act
        var issue = ReadIssue($"GetCrate(Id).Then(d => Ok({value})).Map(y => \"\")");

        // assert
        Assert.Equal("FOAM201", issue.Id);
        Assert.Equal(value, ReadSite(issue));
        Assert.Contains($"cannot take a value of the type '{type}'", issue.GetMessage());
        Assert.Contains(advice, issue.GetMessage());
    }

    [Fact]
    public void Generate_Should_AskForAStaticType_When_TheValueIsDynamic()
    {
        // act
        var issue = ReadIssue("GetCrate(Id).Then(d => Ok(d.Loose)).Map(y => \"\")");

        // assert
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal("d.Loose", ReadSite(issue));
    }

    private static void AssertRejects(string body, string value)
    {
        // act
        var issue = ReadIssue(body);

        // assert
        Assert.Equal("FOAM201", issue.Id);
        Assert.Equal($"Ok({value})", ReadSite(issue));
        Assert.Contains("cannot infer the value type of 'Flow.Ok'", issue.GetMessage());
        Assert.Contains($"'Flow.Ok<T>({value})'", issue.GetMessage());
    }

    private static Diagnostic ReadIssue(string body)
        => Assert.Single(CreateTest(body).Run(allowAuthoredErrors: true).GeneratorDiagnostics);

    private static string ReadSite(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static async Task AssertSameAsync(string body)
    {
        // act
        var run = CreateTest(body).Run();

        // assert
        run.AssertValid();
        await AuthoredResult.AssertSameAsync<string>(run.Output, "Caller", 5);
    }

    private static CompilationTest CreateTest(string body)
        => new(
            Source.Replace("{BODY}", body, StringComparison.Ordinal),
            // The compiler marks a member with a dynamic type with an attribute of this assembly.
            reference: MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
}
