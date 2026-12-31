using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A generic wrapper of a referenced project must accept the same child, and give the same result, as a wrapper of the
/// project that calls it.
/// </summary>
public sealed class ReferencedWrapperTests
{
    private const string Header = """
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;

        """;

    private const string Wrappers =
        Header
        + """
            using static Lib.SExtensions;
            namespace Lib;
            public static class Log
            {
                private static readonly List<string> s_entries = [];
                public static void Add(string entry) { lock (s_entries) { s_entries.Add(entry); } }
                public static string Take() { lock (s_entries) { var text = string.Join(", ", s_entries); s_entries.Clear(); return text; } }
            }
            public static partial class S
            {
                [Step] public readonly partial record struct Note(string Text) { private void Execute() => Log.Add(Text); }
                [Step] public readonly partial record struct Far(int Id)
                {
                    private int Execute() { Log.Add($"far {Id}"); return Id * 10 + 1; }
                }
                [Step] public readonly partial record struct Hold<T>(T Value) { private T Execute() => Value; }
            }
            public sealed record Rejected(int Id);
            public static partial class S
            {
                [Step] public readonly partial record struct Reject(int Id)
                {
                    private Result<int> Execute() => Id < 1 ? Error(new Rejected(Id)) : Ok(Id);
                }
                [Step] public sealed partial record Transaction<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Note("begin").Then(Next).Do(Note("commit"));
                }
                [Step] public sealed partial record UnitOfWork<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Note("open").Then(Next).Do(Note("save"));
                }
                [Step] public sealed partial record Tagged<T>(IStep<T> Next, string Tag)
                {
                    private IStep<T> Execute() => Note(Tag).Then(Next);
                }
                [Step] public sealed partial record Labeled<T>(object? Label, IStep<T> Next, int Number)
                {
                    private IStep<T> Execute() => Note($"{Number} {Label}").Then(Next);
                }
            }
            """;

    private const string BetweenStep = """
        [Step] public sealed partial record Between<T, TNote>(IStep<T> Next, TNote First, TNote Last)
        {
            private IStep<T> Execute()
                => Note($"{typeof(TNote)} {First}").Then(Next).Do(Note($"{typeof(TNote)} {Last}"));
        }
        """;

    // An int constant fits this wrapper, and an int variable does not.
    private const string NarrowWrappers =
        Header
        + """
            namespace Narrow;
            public static partial class S
            {
                [Step] public sealed partial record Between(IStep<int> Next, long First, byte Last)
                {
                    private IStep<int> Execute() => Next;
                }
            }
            """;

    private const string Fails = "Id < 0 ? Error(new Missing(Id)) : Ok(Id * 10 + 1)";

    // The return type and the body of the leaf that the forms call.
    private static readonly (string Name, string Execute)[] s_leaves =
    [
        ("Plain", "int Execute() { Lib.Log.Add($\"load {Id}\"); return Id * 10 + 1; }"),
        (
            "PlainValueTask",
            "async ValueTask<int> Execute() { await Task.Yield(); Lib.Log.Add($\"load {Id}\"); return Id * 10 + 1; }"),
        (
            "PlainTask",
            "async Task<int> Execute() { await Task.Yield(); Lib.Log.Add($\"load {Id}\"); return Id * 10 + 1; }"),
        ("Outcome", $"Result<int> Execute() {{ Lib.Log.Add($\"load {{Id}}\"); return {Fails}; }}"),
        (
            "OutcomeValueTask",
            $"async ValueTask<Result<int>> Execute() {{ await Task.Yield(); Lib.Log.Add($\"load {{Id}}\"); return {Fails}; }}"),
        (
            "OutcomeTask",
            $"async Task<Result<int>> Execute() {{ await Task.Yield(); Lib.Log.Add($\"load {{Id}}\"); return {Fails}; }}")
    ];

    private static readonly Lazy<byte[]> s_library = new(static () => BuildLibrary(withCompetingBetween: false));
    private static readonly Lazy<byte[]> s_competingBetweenLibrary = new(static () =>
        BuildLibrary(withCompetingBetween: true)
    );

    [Theory]
    [InlineData("Transaction(Load(Id))")]
    [InlineData("Transaction(UnitOfWork(Load(Id)))")]
    [InlineData("Transaction(UnitOfWork(Work(Id)))")]
    [InlineData("Transaction(Load(Id).Map(a => a + 1))")]
    [InlineData("Transaction(Load(Id).Then(a => Load(a)))")]
    [InlineData("Transaction(Load(Id).Then(a => Work(a)))")]
    [InlineData("Transaction(Work(Id).Then(a => Load(a)))")]
    [InlineData("Transaction(Work(Id).Then(a => Work(a)))")]
    [InlineData("Transaction(Load(Id).Do(_ => Save()))")]
    [InlineData("Transaction(Save().Then(Load(Id)))")]
    [InlineData("Transaction(from a in Load(Id) from b in Load(a) select b)")]
    [InlineData("Transaction(from a in Load(Id) from b in Load(a) select a + b)")]
    [InlineData("Transaction(from a in Load(Id) where Save() select a)")]
    [InlineData("Transaction(from a in Load(Id) where Check() select a)")]
    [InlineData("Transaction(UnitOfWork(Load(Id).Map(a => a + 1)))")]
    [InlineData("Transaction(UnitOfWork(Load(Id).Then(a => Load(a))))")]
    [InlineData("Transaction(UnitOfWork(from a in Load(Id) from b in Load(a) select b))")]
    [InlineData("Transaction<int>(Load(Id).Then(a => Load(a)))")]
    [InlineData("Transaction<int>(from a in Load(Id) from b in Load(a) where Save() select b)")]
    [InlineData("Transaction<int>(UnitOfWork<int>(Load(Id).Do(_ => Save())))")]
    [InlineData("Transaction(UnitOfWork<int>(Load(Id).Do(_ => Save())))")]
    [InlineData("Transaction<int>(UnitOfWork(Load(Id).Do(_ => Save())))")]
    [InlineData("Load(Id).Then(a => Load(a)).Transaction()")]
    [InlineData("Load(Id).Do(_ => Save()).UnitOfWork().Transaction()")]
    [InlineData("(from a in Load(Id) from b in Load(a) select b).Transaction()")]
    [InlineData("Tagged(Load(Id).Then(a => Load(a)), \"tag\")")]
    [InlineData("Transaction(Tagged(Load(Id).Then(a => Load(a)), \"tag\"))")]
    [InlineData("Load(Id).Then(a => Transaction(Load(a).Then(b => Load(b))))")]
    [InlineData("from a in Load(Id) from b in Transaction(Load(a).Then(c => Load(c))) select a + b")]
    [InlineData("ForEach(new[] { Id, 2 }, i => Transaction(Load(i).Then(a => Load(a)))).Map(items => items[0])")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesAChain(string body)
        => AssertSameResultAsync(body);

    [Theory]
    [InlineData("Transaction(Id > 1 ? Load(Id) : Load(2))")]
    [InlineData("Transaction((Id > 1 ? (Load(Id)) : Id > 0 ? Load(1) : Load(2)))")]
    [InlineData("Transaction(Id > 1 ? Load(Id).Then(a => Load(a)) : Load(2))")]
    [InlineData("Transaction(Id > 1 ? Load(2) : Load(Id).Map(a => a + 1))")]
    [InlineData("Transaction(Id > 1 ? Ok(5) : Load(Id).Do(_ => Save()))")]
    [InlineData("Transaction(Id > 1 ? Load(Id).Do(_ => Save()) : Ok(5))")]
    [InlineData("Transaction(Id > 1 ? UnitOfWork(Load(Id)) : UnitOfWork(Load(2).Do(_ => Save())))")]
    [InlineData("Transaction(UnitOfWork(Id > 1 ? Load(Id) : Load(2)))")]
    [InlineData("Transaction((Id > 1 ? Load(Id) : Load(2)).Then(a => Load(a)))")]
    [InlineData("Transaction(Load(Id).Then(a => a > 1 ? Load(a) : Load(2)))")]
    [InlineData("Transaction(Load(Id).Then(a => a > 1 ? Load(a).Map(b => a + b) : Load(2)))")]
    [InlineData("Transaction(from a in Id > 1 ? Load(Id) : Load(2) from b in a > 30 ? Load(a) : Load(2) select b)")]
    [InlineData("Tagged(Id > 1 ? Load(Id) : Load(2), \"tag\")")]
    [InlineData("(Id > 1 ? Load(Id) : Load(2)).Transaction().UnitOfWork()")]
    [InlineData("Load(Id).Then(a => Transaction(a > 1 ? Load(a) : Load(2)))")]
    [InlineData("Transaction(Id is > 1 and var v ? Load(v) : Load(2))")]
    [InlineData("Transaction(Id is var v && v > 1 ? Load(v).Then(a => Load(a + v)) : Load(2))")]
    [InlineData("Transaction((Id is var v ? Load(v) : Load(2)).Map(a => a + v).Then(a => Load(a)))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesAConditional(string body)
        => AssertSameResultAsync(body);

    [Theory]
    [InlineData("Transaction(Id switch { 1 => Load(1), _ => Load(2) })")]
    [InlineData("Transaction(Id switch { var v when v > 1 => Load(v).Map(a => a + v), _ => Load(2) })")]
    [InlineData("Transaction(Id > 1 ? Id switch { 2 => Load(1), _ => Load(2) } : Load(Id))")]
    [InlineData("Transaction((Id switch { 1 => Load(1), _ => Load(2) }).Then(a => Load(a)))")]
    [InlineData("Transaction(Load(Id).Then(a => a switch { 1 => Load(a), _ => Load(2) }))")]
    [InlineData("Transaction(Load(Id).Then(a => a > 1 ? Ok(a) : Error(new Missing(a))))")]
    [InlineData("Load(Id).Then(a => Transaction(a switch { 1 => Load(a), _ => Load(2) }))")]
    [InlineData("Tagged(Id switch { 1 => Load(1), _ => Load(2) }, \"tag\")")]
    [InlineData("Tagged(Id switch { var v when v > 1 => Load(v).Map(a => a + v), _ => Load(2) }, \"tag\")")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesASwitch(string body)
        => AssertSameResultAsync(body);

    [Theory]
    [InlineData("Transaction(ForEach(new[] { 1, 2 }, i => Load(i))).Map(items => items[0])")]
    [InlineData("Transaction(ForEach(new[] { 1, 2 }, i => Load(i)).Then(items => Load(items[1])))")]
    [InlineData("Load(Id).Then(a => Transaction(ForEach(new[] { a, 2 }, i => Load(i)))).Map(items => items[0])")]
    [InlineData("Transaction(Using(Load(Id), a => Load(a), _ => Ok()))")]
    [InlineData("Transaction(Using(Load(Id), a => a > 1 ? Load(a) : Load(2), a => When(a > 1, Save())))")]
    [InlineData("Using(Load(Id), a => Load(a), _ => Ok()).Transaction().UnitOfWork()")]
    [InlineData("Transaction(Provide(Load(Id), new Box(1)))")]
    [InlineData("from a in Load(Id) from b in Transaction(Provide(Load(a), new Box(a))) select a + b")]
    [InlineData("Transaction(Load(Id).Finally(Save()))")]
    [InlineData("Transaction(UnitOfWork(Load(Id).Finally(Save()).Then(a => Load(a))))")]
    [InlineData("Tagged(tag: \"tag\", next: Load(Id).Finally(Save()))")]
    [InlineData("Tagged(tag: \"tag\", next: from a in Load(Id) where Save() select a + 1)")]
    [InlineData("Transaction(Load(Id).Do(a => When(a > 1, Save())))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesAnotherOperation(string body)
        => AssertSameResultAsync(body);

    [Theory]
    [InlineData("Transaction(new S.Load(Id).Then(a => Load(a)))")]
    [InlineData("Transaction(Load(Id).Then(a => new S.Load(a)))")]
    [InlineData("Transaction(Id > 1 ? new S.Load(Id) : new S.Load(2))")]
    [InlineData("Transaction(new App.S.Keep<int>(Id).Finally(Save()))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesAConstructedStep(string body)
        => AssertSameResultAsync(body);

    [Theory]
    [InlineData("Transaction(Numbered(Load(Id), 1))")]
    [InlineData("Transaction(Numbered(Load(Id).Then(a => Load(a)), 1))")]
    [InlineData("Transaction(Numbered(number: 1, next: Load(Id)))")]
    [InlineData("Transaction(Id > 1 ? Numbered(Load(Id), 1) : Numbered(Load(2), 2))")]
    [InlineData("Tagged(Numbered(Load(Id), 1), \"tag\")")]
    [InlineData("Transaction(Paired(Widen(Id), 2)).Map(value => (int)value)")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesAWrapperWithAnArgument(
        string body)
        => AssertSameResultAsync(body);

    // The branches run at the same time, so the order of their notes is open.
    [Theory]
    [InlineData("Transaction(WhenAll(Load(Id), Load(2))).Map(both => both.Item1 + both.Item2)")]
    [InlineData("Transaction(WhenAll(Load(Id), Load(2)).Then((a, b) => Load(a + b)))")]
    [InlineData("Transaction(WhenAll(Load(Id), Load(2)).Map(both => both.Item1))")]
    [InlineData("Transaction(Id > 1 ? WhenAll(Load(Id), Load(2)).Map(both => both.Item1) : Load(2))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesParallelSteps(string body)
        => AssertSameResultAsync(body, compareNotes: false);

    // Only a step that can fail takes OrElse.
    [Theory]
    [InlineData("Transaction(Load(Id).OrElse(e => Load(2)).Then(a => Load(a)))")]
    [InlineData("Transaction(from a in Load(Id).OrElse(e => Load(2)) from b in Load(a) select b)")]
    [InlineData("Transaction(Id < 1 ? Load(Id).OrElse(e => Ok(4)) : Load(2))")]
    [InlineData("Transaction(Load(Id).OrElse(e => Load(2)).Finally(Save()))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesARecovery(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[3..]);

    [Theory]
    [InlineData(
        "Transaction(Load(Id).Do(_ => Save())).Then(_ => Transaction(Wait(Id).Then(Wait(2)))).Then(_ => Load(Id))")]
    [InlineData("Transaction(FindName(Id).Do(_ => Save())).Map(name => name is null ? 0 : name.Length)")]
    [InlineData("Transaction(Id > 1 ? FindName(Id) : FindName(0)).Map(name => name is null ? 0 : name.Length)")]
    [InlineData(
        "Transaction(Id > 1 ? GetName(2) : FindName(Id).Do(_ => Save())).Map(name => name is null ? 0 : name.Length)")]
    [InlineData(
        "Transaction(Id > 1 ? FindName(Id) : GetName(2).Do(_ => Save())).Map(name => name is null ? 0 : name.Length)")]
    [InlineData(
        "Transaction(Id > 1 ? Ok(\"n\") : FindName(Id).Do(_ => Save())).Map(name => name is null ? 0 : name.Length)")]
    [InlineData(
        "(Id > 1 ? Ok(\"n\") : FindName(Id).Do(_ => Save())).Transaction().Map(name => name is null ? 0 : name.Length)")]
    [InlineData(
        "Transaction(Id > 1 ? Ok((Left: \"n\", Right: 1)) : FindName(Id).Map(n => (Left: n, Right: 2))).Map(pair => pair.Left is null ? 0 : pair.Right)")]
    [InlineData(
        "Transaction(Id > 1 ? Ok(new string[] { \"n\" }) : Ok(new string?[] { null }).Do(_ => Save())).Map(names => names[0] is null ? 0 : 1)")]
    [InlineData("Transaction(FindName(Id).Finally(Save())).Map(name => name is null ? 0 : name.Length)")]
    [InlineData(
        "Transaction(Id > 1 ? Ok<string?>(\"a\") : Ok<string?>(null)).Map(name => name is null ? 0 : name.Length)")]
    [InlineData(
        "Transaction(Id switch { 1 => Ok<string?>(\"a\"), _ => Ok<string?>(null) }).Map(name => name is null ? 0 : 1)")]
    [InlineData(
        "(Id > 1 ? Ok<string?>(\"a\") : Ok<string?>(null)).Transaction().Map(name => name is null ? 0 : name.Length)")]
    [InlineData(
        "Transaction(ForEach(new[] { 1, 2 }, i => FindName(i))).Map(names => names[0] is null ? 0 : names[0]!.Length)")]
    [InlineData("Transaction(GetPair(Id).Do(_ => Save())).Map(pair => pair.Left + pair.Right)")]
    [InlineData("Transaction(Id switch { 1 => GetPair(1), _ => GetPair(2) }).Map(pair => pair.Left + pair.Right)")]
    [InlineData("Transaction(Id > 1 ? GetPair(Id) : GetPair(2)).Map(pair => pair.Left + pair.Right)")]
    [InlineData("Transaction(GetPair(Id).Then(pair => Load(pair.Left)))")]
    [InlineData("Transaction(Keep(Id).Then(a => Load(a)))")]
    [InlineData("Transaction(Keep((Left: Id, Right: 2)).Do(_ => Save())).Map(pair => pair.Left + pair.Right)")]
    public Task Generate_Should_KeepTheTypeOfTheValue_When_AReferencedWrapperTakesAPlainLeaf(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    // The value of the wrapper is 'string?', and the value of the composition is 'string'.
    [Theory]
    [InlineData("Transaction(Id > 1 ? Ok<string?>(\"a\") : Ok<string?>(null)).Map(name => name ?? \"none\")")]
    [InlineData("Transaction(Id switch { 1 => Ok<string?>(\"a\"), _ => Ok<string?>(null) }).Map(name => name ?? \"none\")")]
    [InlineData("Transaction(Id > 1 ? Ok(FindText(Id)) : Ok<string?>(\"b\")).Map(name => name ?? \"none\")")]
    [InlineData("Tagged(Id > 1 ? Ok<string?>(\"a\") : Ok<string?>(null), \"tag\").Map(name => name ?? \"none\")")]
    [InlineData("from name in Transaction(Id > 1 ? Ok<string?>(\"a\") : Ok<string?>(null)) select name ?? \"none\"")]
    [InlineData("Transaction(FindName(Id).Then(n => n is not null ? GetName(1).Map(c => n) : GetName(2)))")]
    [InlineData("FindName(Id).Then(n => Transaction(n is not null ? GetName(1).Map(c => n) : GetName(2)))")]
    [InlineData("Transaction(FindName(Id).Then(n => n is var s && s != null ? Ok(s) : Ok(\"b\")))")]
    public Task Generate_Should_KeepTheTypeOfTheValue_When_TheCompositionReturnsItWithoutTheAnnotation(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1], result: "string");

    [Theory]
    [InlineData("CS8602", "Transaction(Id > 1 ? Ok<string?>(\"a\") : Ok<string?>(null)).Map(name => name.Trim())")]
    [InlineData("CS8602", "Transaction(Id > 1 ? Ok(\"n\") : FindName(Id).Do(_ => Save())).Map(name => name.Trim())")]
    [InlineData("CS8619", "Transaction(Id > 1 ? Ok<string?>(\"a\") : Ok<string?>(null))")]
    [InlineData("CS8619", "Tagged(Id > 1 ? Ok<string?>(\"a\") : Ok<string?>(null), \"tag\")")]
    public void Generate_Should_KeepTheWarningsOfTheAuthor_When_AReferencedWrapperGivesANullableValue(
        string id,
        string body)
    {
        // arrange
        var local = Create(body, s_leaves[..1], isReferenced: false, result: "string");
        var referenced = Create(body, s_leaves[..1], isReferenced: true, result: "string");

        // act
        var expected = ReadWarnings(local.Run());
        var actual = ReadWarnings(referenced.Run());

        // assert
        Assert.StartsWith("Steps.cs", Assert.Single(expected.Distinct()));
        Assert.Contains(id, expected[0]);
        Assert.Equal(expected, actual);
    }

    // No warning can come from these calls, so the generated code holds them as they are written.
    [Theory]
    [InlineData("Transaction(GetName(Id))", "return Transaction(__child____);")]
    [InlineData("Transaction(FindName(Id)).Map(name => name ?? \"none\")", "return Transaction(__child_____);")]
    [InlineData("Tagged(GetName(Id), \"tag\")", "return Tagged(__child____, \"tag\");")]
    public void Generate_Should_KeepTheCallAsWritten_When_NoAnnotationIsLost(string body, string call)
    {
        // arrange
        var test = Create(body, s_leaves[..1], isReferenced: true, result: "string");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains(
            run.Result.GeneratedSources,
            file => file.SourceText.ToString().Split('\n').Any(line => line.Trim() == call));
    }

    // The earlier value has no type until the factories exist. C# infers T from the other operand, which gives another
    // type here.
    [Theory]
    [InlineData("Widen(Id).Then(b => Transaction(Load(Id).Map(c => First(c, b)))).Map(value => (int)value)")]
    [InlineData(
        "Widen(Id).Then(b => Transaction(Load(Id).Finally(Save()).Map(c => First(c, b)))).Map(value => (int)value)")]
    [InlineData(
        "Widen(Id).Then(b => Transaction(Id switch { 1 => Ok(First(b, 1)), _ => Ok(2L) })).Map(value => (int)value)")]
    [InlineData(
        "from b in Widen(Id) from r in Transaction(Load(Id).Finally(Save()).Map(c => First(c, b))) select (int)r")]
    [InlineData(
        "from b in Widen(Id) from r in Transaction(from c in Load(Id) let d = b select First(c, d)) select (int)r")]
    [InlineData(
        "GetAnimal().Then(b => Transaction(GetDog().Finally(Save()).Map(c => First(c, b)))).Map(animal => animal.Legs)")]
    [InlineData(
        "FindName(Id).Then(b => Transaction(GetName(Id).Finally(Save()).Map(c => First(c, b)))).Map(name => name?.Length ?? 0)")]
    [InlineData(
        "FindName(Id).Then(b => Transaction(GetName(Id).Finally(Save()).Map(c => First(b, c)))).Map(name => name?.Length ?? 0)")]
    [InlineData(
        "Widen(Id).Then(b => Transaction(Load(Id).Finally(Save()).Map(c => (c, d: b)).Map(p => First(p.c, p.d)))).Map(value => (int)value)")]
    [InlineData(
        "Widen(Id).Then(b => Transaction(Load(Id).Finally(Save()).Map(c => b.Or(c)))).Map(value => (int)value)")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AGenericMethodInAChildReadsAnEarlierValue(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    [Fact]
    public Task Generate_Should_KeepTheAnnotation_When_AGenericMethodInAChildReadsAnEarlierNullableValue()
        => AssertSameResultAsync(
            "FindName(Id).Then(b => Transaction(GetName(Id).Finally(Save()).Map(c => First(b, c))))",
            leaves: s_leaves[..1],
            result: "string?");

    // The wrapper has a second argument, so only the child gives the type. These children do not depend on a guess.
    [Theory]
    [InlineData("Load(Id).Then(b => Tagged<int>(Load(Id).Map(c => First(c, b)), \"tag\"))")]
    [InlineData("Load(Id).Then(b => Tagged<int>(Load(Id).Map(c => b.Or(c)), \"tag\"))")]
    [InlineData("Load(Id).Then(b => Tagged(Id > 1 ? Load(Id) : Load(First(b, 1)), \"tag\"))")]
    [InlineData("Load(Id).Then(b => Tagged(First(b, 1) > 1 ? Load(Id) : Load(2), \"tag\"))")]
    [InlineData("Load(Id).Then(b => Tagged(Load(Id).Map(c => At(c, b)), \"tag\"))")]
    [InlineData("Load(Id).Then(b => Tagged(Load(Id).Map(c => new[] { c }.Count(x => x > b)), \"tag\"))")]
    [InlineData("GetName(Id).Then(b => Tagged(Load(Id).Map(c => b.Contains(\"n\") ? c : 2), \"tag\"))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_TheEarlierValueDoesNotDecideTheType(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    // Only the linked plan has the type of the earlier value, and the child decides the type argument with it.
    [Theory]
    [InlineData("Load(Id).Then(b => Tagged(Load(Id).Map(c => First(c, b)), \"tag\"))")]
    [InlineData("Widen(Id).Then(b => Tagged(Load(Id).Map(c => First(c, b)), \"tag\")).Map(value => (int)value)")]
    [InlineData("Widen(Id).Then(b => Tagged(Load(Id).Map(c => c + b), \"tag\" + b)).Map(value => (int)value)")]
    [InlineData("Widen(Id).Then(b => Tagged(Ok(First(b, 1)), \"tag\" + b)).Map(value => (int)value)")]
    [InlineData(
        "Widen(Id).Then(b => Tagged(tag: \"tag\", next: Provide(Ok(First(1, b)), new Box(1)))).Map(value => (int)value)")]
    [InlineData(
        "Widen(Id).Then(b => Tagged<long>(Id > 1 ? Ok(First(b, 1)) : Ok(First(1, b)), \"tag\")).Map(value => (int)value)")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AnEarlierValueDecidesTheTypeBesideASecondArgument(
        string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    // The second type argument comes from the plain arguments, and the linked plan has the type of the earlier value.
    [Theory]
    [InlineData("Load(Id).Then(b => Between(Load(Id), 1, b))")]
    // An int variable does not fit the byte of the other wrapper.
    [InlineData("Load(Id).Then(b => Between(Load(Id), 1L, b))")]
    [InlineData("Load(Id).Then(b => Between(last: 1, first: b, next: Load(Id)))")]
    [InlineData("Load(Id).Then(b => Load(Id).Between(1L, b))")]
    [InlineData("Load(Id).Then(b => Between(Load(b).Finally(Save()), 1L, b))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AnEarlierValueIsOneOfTwoPlainArguments(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    // C# binds each of these children before the factories exist, because no part of it is a step of the project. It
    // leaves the earlier value out, so its own type argument for the wrapper is wrong.
    [Theory]
    [InlineData("Transaction(Ok(First(b, 1)))")]
    [InlineData("Transaction(Ok(First(1, b)))")]
    [InlineData("Transaction(Id > 1 ? Ok(First(b, 1)) : Ok(First(1, b)))")]
    [InlineData("Transaction(Id > 1 ? Ok(First(1, b)) : Ok(First(b, 1)))")]
    [InlineData("Transaction(Id switch { 1 => Ok(First(b, 1)), _ => Ok(First(1, b)) })")]
    [InlineData("Transaction(Provide(Ok(First(b, 1)), new Box(1)))")]
    [InlineData("Transaction(Using(Far(Id), a => Ok(First(b, a)), _ => Note(\"disposed\")))")]
    [InlineData("Transaction(Ok(First(b, 1)).Finally(Note(\"finally\")))")]
    [InlineData("Transaction(Ok(First(b, 1)).Do(_ => Note(\"done\")))")]
    [InlineData("Transaction(Ok(1).Map(c => First(c, b)))")]
    [InlineData("Transaction(Ok(1).Then(c => Ok(First(c, b))))")]
    [InlineData("Transaction(Far(Id).Map(c => First(c, b)))")]
    [InlineData("Transaction(Reject(Id).OrElse(_ => Ok(4)).Map(c => First(c, b)))")]
    [InlineData("Transaction(from c in Far(Id) select First(c, b))")]
    [InlineData("Transaction(from c in Far(Id) let d = First(c, b) select d)")]
    [InlineData("Transaction(from c in Far(Id) from d in Ok(First(b, c)) select d)")]
    [InlineData("Transaction(WhenAll(Ok(1), Ok(First(b, 1)))).Map(both => both.Item2)")]
    [InlineData("Transaction(ForEach(new[] { 1, 2 }, i => Ok(First(b, i)))).Map(items => items[0])")]
    [InlineData("Transaction(UnitOfWork(Id > 1 ? Ok(First(b, 1)) : Ok(First(1, b))))")]
    [InlineData("Transaction(Numbered(Id > 1 ? Ok(First(b, 1)) : Ok(First(1, b)), 1))")]
    [InlineData("(Id > 1 ? Ok(First(b, 1)) : Ok(First(1, b))).Transaction()")]
    [InlineData("Transaction(Id > 1 ? Ok(Take(b, 1)) : Ok(Give(1, b)))")]
    [InlineData("Transaction(Id > 1 ? Ok(Pack(b)) : Ok(Pack(b)))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_CSharpBindsAChildWithoutTheEarlierValue(string wrapper)
        => AssertSameResultAsync($"Widen(Id).Then(b => {wrapper}).Map(value => (int)value)", leaves: s_leaves[..1]);

    [Theory]
    [InlineData("from b in Widen(Id) from r in Transaction(Id > 1 ? Ok(First(b, 1)) : Ok(First(1, b))) select (int)r")]
    [InlineData(
        "from b in Widen(Id) let d = b from r in Transaction(Provide(Ok(First(d, 1)), new Box(1))) select (int)r")]
    [InlineData(
        "Widen(Id).Then(b => Ok(First(b, 1)).Then(d => Transaction(Far(Id).Map(c => First(c, d))))).Map(r => (int)r)")]
    [InlineData("FindNumber(Id).Then(b => Transaction(Id > 1 ? Ok(First(b, 1)) : Ok(First(1, b)))).Map(r => r ?? 0)")]
    [InlineData("FindNumber(Id).Then(b => Transaction(Provide(Ok(First(1, b)), new Box(1)))).Map(r => r ?? 0)")]
    [InlineData(
        "FindName(Id).Then(b => Transaction(Id > 1 ? Ok(First(b, \"x\")) : Ok(First(\"x\", b)))).Map(r => r?.Length ?? 0)")]
    [InlineData(
        "FindName(Id).Then(b => Transaction(Provide(Ok(First(\"x\", b)), new Box(1)))).Map(r => r?.Length ?? 0)")]
    [InlineData("GetAnimal().Then(b => Transaction(GetDog().Map(c => c.Or(b)))).Map(animal => animal.Legs)")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_CSharpGuessesTheTypeOfTheChild(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    // A step without a child takes its type argument from the plain arguments.
    [Theory]
    [InlineData("Widen(Id).Then(b => Hold(First(b, 1L))).Map(value => (int)value)")]
    [InlineData("Widen(Id).Then(b => Transaction(Hold(First(b, 1L)).Map(c => c + 1))).Map(value => (int)value)")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedLeafReadsAnEarlierValue(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    // Without the type of the value, C# binds the overload for 'object', or an extension in place of the member.
    [Theory]
    [InlineData("Transaction(Load(Id).Finally(Save()).Map(a => a.Describe()))")]
    [InlineData("Transaction(Load(Id).Finally(Save()).Map(a => Pack(a)))")]
    [InlineData("Transaction<int>(Load(Id).Finally(Save()).Map(a => a.Describe()))")]
    [InlineData("Load(Id).Then(a => Transaction(Id > 1 ? Ok(a.Describe()) : Ok(a.Describe())))")]
    [InlineData("Load(Id).Then(a => Tagged(Load(Id).Map(b => Pack(a)), \"tag\"))")]
    [InlineData("GetBox(Id).Then(box => Transaction(Id > 1 ? Ok(box.Total()) : Ok(box.Total())))")]
    [InlineData("GetBox(Id).Then(box => Tagged(Load(Id).Map(a => box.Total()), \"tag\"))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_CSharpBindsAnotherMethodInTheChild(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    // C# binds Total() to the extension until the factories exist, so the type of the argument is a guess.
    [Theory]
    [InlineData("Transaction(GetBox(Id).Then(box => Keep(box.Total())))")]
    [InlineData("Transaction(GetBox(Id).Then(box => Id > 1 ? Keep(box.Total()) : Keep(box.Total())))")]
    [InlineData("Transaction(from box in GetBox(Id) from total in Keep(box.Total()) select total)")]
    public void Generate_Should_ReportTheCall_When_AReferencedWrapperTakesAGuessedType(string body)
    {
        // arrange
        var local = Create(body, s_leaves[..1], isReferenced: false);
        var referenced = Create(body, s_leaves[..1], isReferenced: true);

        // act
        var expected = local.Run().GeneratorDiagnostics.Select(ReadMessage).ToArray();
        var actual = referenced.Run().GeneratorDiagnostics.Select(ReadMessage).ToArray();

        // assert
        Assert.StartsWith("FOAM206 Foam cannot infer the type arguments for 'Keep(box.Total())'", expected[0]);
        Assert.Equal(expected, actual);
    }

    // The type exists only after generation. The linked plan has its name.
    [Theory]
    [InlineData("Transaction(GetErrors()).Then(_ => Load(Id))")]
    [InlineData("Transaction(GetErrors()).Then(errors => Load(errors.Count + Id))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_TheValueOfAWrapperNamesAGeneratedType(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    [Theory]
    [InlineData("Labeled(FindName(Id), Load(Id), 4)")]
    [InlineData("Labeled(next: Load(Id), label: FindName(Id), number: 4)")]
    [InlineData("Labeled(number: 4, label: FindName(Id), next: Load(Id))")]
    [InlineData("Labeled(next: Load(Id), number: 4, label: FindName(Id))")]
    [InlineData("Labeled(Far(Id), Load(Id), 4)")]
    [InlineData("Labeled(next: Load(Id), label: Far(Id), number: 4)")]
    [InlineData("Labeled(number: 4, label: Far(Id), next: Load(Id))")]
    [InlineData("Labeled(Ok(Id), Load(Id), 4)")]
    [InlineData("Labeled(next: Load(Id), label: Ok(Id), number: 4)")]
    [InlineData("Labeled(number: 4, label: Ok(Id), next: Load(Id))")]
    [InlineData("Labeled(FindText(Id), Load(Id), 4)")]
    [InlineData("Labeled(next: Load(Id), label: FindText(Id), number: 4)")]
    [InlineData("Labeled(number: 4, label: FindText(Id), next: Load(Id))")]
    [InlineData("Lib.S.Between<int, App.S.FindName>(first: FindName(Id), next: Load(Id), last: FindName(Id))")]
    public Task Generate_Should_PreserveValueInputs_When_AWrapperTakesAStepAsAValue(string body)
        => AssertSameResultAsync(body, leaves: s_leaves[..1]);

    [Theory]
    [InlineData(false, "Labeled((string?)null, Load(Id), FindName(Id))", 3)]
    [InlineData(true, "Labeled((string?)null, Load(Id), FindName(Id))", 3)]
    [InlineData(false, "Labeled(label: (string?)null, number: FindName(Id), next: Load(Id))", 2)]
    [InlineData(true, "Labeled(label: (string?)null, number: FindName(Id), next: Load(Id))", 2)]
    public void Generate_Should_RejectTheArgument_When_AWrapperExpectsADifferentValueType(
        bool referenced,
        string body,
        int position)
    {
        // arrange
        var test = Create(body, s_leaves[..1], referenced);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(
            [$"Argument {position}: cannot convert from 'App.S.FindName' to 'int'"],
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic =>
                    diagnostic.Id == "CS1503" && diagnostic.Location.SourceTree?.FilePath == "Steps.cs"
                )
                .Select(diagnostic => diagnostic.GetMessage()));
    }

    private static async Task AssertSameResultAsync(
        string body,
        bool compareNotes = true,
        (string Name, string Execute)[]? leaves = null,
        string result = "int")
    {
        // arrange
        leaves ??= s_leaves;
        var local = Create(body, leaves, isReferenced: false, result);
        var referenced = Create(body, leaves, isReferenced: true, result);

        // act
        var expected = await RunAsync(local, libraryImage: null, compareNotes);
        var actual = await RunAsync(referenced, ReadLibrary(body), compareNotes);

        // assert
        Assert.Equal(5 * leaves.Length, expected.Compiled.Length);
        Assert.Equal(expected.Compiled, expected.Walked);
        Assert.Equal(expected.Compiled, actual.Compiled);
        Assert.Equal(expected.Compiled, actual.Walked);
    }

    private static async Task<(string[] Compiled, string[] Walked)> RunAsync(
        CompilationTest test,
        byte[]? libraryImage,
        bool withNotes)
    {
        var run = test.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var context = new AssemblyLoadContext(nameof(ReferencedWrapperTests), isCollectible: true);
        try
        {
            if (libraryImage is not null)
            {
                using var library = new MemoryStream(libraryImage);
                context.LoadFromStream(library);
            }
            using var image = new MemoryStream();
            Assert.True(run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            image.Position = 0;
            var host = context.LoadFromStream(image).GetType("App.Host", throwOnError: true)!;
            var execute = host.GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static)!;
            return await (Task<(string[], string[])>)execute.Invoke(null, [withNotes])!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static string[] ReadWarnings(RunResult run)
        =>
        [
            .. run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
                .Select(static diagnostic => diagnostic.ToString())
        ];

    private static string ReadMessage(Diagnostic diagnostic) => diagnostic.Id + " " + diagnostic.GetMessage();

    private static CompilationTest Create(
        string body,
        (string Name, string Execute)[] leaves,
        bool isReferenced,
        string result = "int")
    {
        var compositions = leaves.Select(leaf =>
            $$"""
            namespace App.{{leaf.Name}}
            {
                using static App.{{leaf.Name}}.SExtensions;
                public static partial class S
                {
                    [Step] public readonly partial record struct Load(int Id) { private {{leaf.Execute}} }
                    [Step] public sealed partial record Work(int Id) { private IStep<int> Execute() => new Load(Id).Do(_ => Save()); }
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<{{result}}> Execute() => {{body}};
                }
            }

            """
        );
        var runs = leaves.Select(leaf =>
            $"await AddAsync({leaf.Name}.Run.Plan, static id => new {leaf.Name}.Run(id));\n"
        );
        var withCompetingBetween = UsesBetweenOverloads(body);
        var betweenImports = withCompetingBetween ? "using static Narrow.SExtensions;" : "";
        var test = new CompilationTest(
            Header
                + $$"""
                using Lib;
                using App;
                using static Lib.SExtensions;
                using static App.SExtensions;
                {{betweenImports}}
                using static App.Helpers;

                namespace App
                {
                    public sealed record Missing(int Id);
                    public sealed record Box(int Size) { public int Total() => Size; }
                    public static class BoxExtensions { public static double Total(this Box box) => 9; }
                    public class Animal { public int Legs => 4; }
                    public sealed class Dog : Animal;
                    public static class Helpers
                    {
                        public static T First<T>(T first, T second) => first;
                        public static T Or<T>(this T first, T second) => first;
                        public static T At<T>(T value, int index) => value;
                        public static T Take<T, U>(T first, U second) => first;
                        public static U Give<T, U>(T first, U second) => second;
                        public static string Pack(object value) => "object";
                        public static int Pack(int value) => 3;
                        public static long Pack(long value) => 4;
                        public static string Describe(this object value) => "object";
                        public static int Describe(this int value) => value;
                        public static string? FindText(int id) => id > 1 ? "t" : null;
                    }
                    public static partial class S
                    {
                        [Step] public readonly partial record struct GetAnimal { private Animal Execute() => new(); }
                        [Step] public readonly partial record struct GetDog { private Dog Execute() => new(); }
                        [Step] public readonly partial record struct Save { private void Execute() => Lib.Log.Add("saved"); }
                        [Step] public readonly partial record struct Check { private Result<Unit> Execute() => Ok(); }
                        [Step] public readonly partial record struct Wait(int Id) { private async Task Execute() => await Task.Yield(); }
                        [Step] public readonly partial record struct GetName(int Id) { private string Execute() => "n" + Id; }
                        [Step] public readonly partial record struct FindName(int Id)
                        {
                            private string? Execute() => Id > 1 ? "n" + Id : null;
                        }
                        [Step] public readonly partial record struct FindNumber(int Id)
                        {
                            private int? Execute() => Id > 1 ? Id : null;
                        }
                        [Step] public readonly partial record struct GetPair(int Id)
                        {
                            private async Task<(int Left, int Right)> Execute() { await Task.Yield(); return (Id, 2); }
                        }
                        [Step] public readonly partial record struct GetBox(int Id) { private Box Execute() => new(Id); }
                        [Step] public readonly partial record struct Keep<T>(T Value) { private T Execute() => Value; }
                        [Step] public readonly partial record struct Widen(int Id) { private long Execute() => Id; }
                        [Step] public sealed partial record Numbered<T>(IStep<T> Next, int Number)
                        {
                            private IStep<T> Execute() => Note($"number {Number}").Then(Next);
                        }
                        [Step] public sealed partial record Paired<T>(IStep<T> Next, T Other)
                        {
                            private IStep<T> Execute() => Note($"other {Other}").Then(Next);
                        }
                        [Step] public readonly partial record struct Deny(int Id)
                        {
                            private Result<int> Execute() => Id < 0 ? Error(new Missing(Id)) : Ok(Id);
                        }
                        [Step] public readonly partial record struct GetErrors { private List<Deny.Error> Execute() => []; }
                    }

                    public static class Host
                    {
                        public static async Task<(string[] Compiled, string[] Walked)> RunAsync(bool withNotes)
                        {
                            var compiled = new List<string>();
                            var walked = new List<string>();
                            {{string.Concat(runs)}}
                            return (compiled.ToArray(), walked.ToArray());

                            async Task AddAsync<TStep, T>(Plan<TStep, T> plan, Func<int, TStep> create)
                                where TStep : IStep<T>
                            {
                                foreach (var id in new[] { -1, 0, 1, 2, 3 })
                                {
                                    compiled.Add(await ReadAsync(plan, create(id)));
                                    walked.Add(await ReadAsync(plan.RewriteWithoutCompiledMethods(), create(id)));
                                }
                            }

                            async Task<string> ReadAsync<TStep, T>(Plan<TStep, T> plan, TStep step)
                                where TStep : IStep<T>
                            {
                                var result = await StepRuntime.Default.RunAsync(plan, step, default);
                                var notes = Lib.Log.Take();
                                var contract = (StepContractAttribute)Attribute.GetCustomAttribute(typeof(TStep), typeof(StepContractAttribute))!;
                                var errors = string.Join(", ", contract.Errors.Select(static error => error.Name));
                                return $"{step} [{errors}]: {(result.IsOk ? result.Value : result.Error.Value)} {(withNotes ? notes : "")}";
                            }
                        }
                    }
                }

                """
                + string.Concat(compositions),
            reference: isReferenced ? MetadataReference.CreateFromImage(ReadLibrary(body)) : null);
        if (!isReferenced)
        {
            AddWrappers(test, withCompetingBetween);
        }
        return test;
    }

    private static bool UsesBetweenOverloads(string body) => body.Contains("=> Between(", StringComparison.Ordinal);

    private static byte[] ReadLibrary(string body)
        => (UsesBetweenOverloads(body) ? s_competingBetweenLibrary : s_library).Value;

    private static byte[] BuildLibrary(bool withCompetingBetween)
    {
        var test = new CompilationTest("", "Library");
        AddWrappers(test, withCompetingBetween);
        var run = test.Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return image.ToArray();
    }

    private static void AddWrappers(CompilationTest test, bool withCompetingBetween)
    {
        var between = "public static partial class S\n{\n" + BetweenStep + "\n}";
        test.Add(Wrappers + "\n" + between, "Wrappers.cs");
        if (withCompetingBetween)
        {
            test.Add(NarrowWrappers, "NarrowWrappers.cs");
        }
    }
}
