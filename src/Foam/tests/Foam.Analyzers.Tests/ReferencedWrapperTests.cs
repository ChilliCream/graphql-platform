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
            using static Lib.Steps;
            namespace Lib;
            public static class Log
            {
                private static readonly List<string> s_entries = [];
                public static void Add(string entry) { lock (s_entries) { s_entries.Add(entry); } }
                public static string Take() { lock (s_entries) { var text = string.Join(", ", s_entries); s_entries.Clear(); return text; } }
            }
            [Step] public readonly partial record struct Note(string Text) { private void Execute() => Log.Add(Text); }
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

    private static readonly Lazy<byte[]> s_library = new(static () =>
    {
        var run = new CompilationTest(Wrappers, "Library").Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return image.ToArray();
    });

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

    // The branches run at the same time, so the order of their notes is open.
    [Theory]
    [InlineData("Transaction(WhenAll(Load(Id), Load(2)).Map(both => both.Item1))")]
    [InlineData("Transaction(Id > 1 ? WhenAll(Load(Id), Load(2)).Map(both => both.Item1) : Load(2))")]
    public Task Generate_Should_GiveTheResultOfOneProject_When_AReferencedWrapperTakesParallelSteps(string body)
        => AssertSameResultAsync(body, compareNotes: false);

    // Only a step that can fail takes OrElse.
    [Theory]
    [InlineData("Transaction(Load(Id).OrElse(e => Load(2)).Then(a => Load(a)))")]
    [InlineData("Transaction(from a in Load(Id).OrElse(e => Load(2)) from b in Load(a) select b)")]
    [InlineData("Transaction(Id < 1 ? Load(Id).OrElse(e => Ok(4)) : Load(2))")]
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
    [InlineData("Transaction(GetPair(Id).Do(_ => Save())).Map(pair => pair.Left + pair.Right)")]
    [InlineData("Transaction(Id > 1 ? GetPair(Id) : GetPair(2)).Map(pair => pair.Left + pair.Right)")]
    [InlineData("Transaction(GetPair(Id).Then(pair => Load(pair.Left)))")]
    [InlineData("Transaction(Keep(Id).Then(a => Load(a)))")]
    [InlineData("Transaction(Keep((Left: Id, Right: 2)).Do(_ => Save())).Map(pair => pair.Left + pair.Right)")]
    public Task Generate_Should_KeepTheTypeOfTheValue_When_AReferencedWrapperTakesAPlainLeaf(string body)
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

    [Theory]
    [InlineData("int", "Id switch { 1 => Load(1), _ => Load(2) }", "")]
    [InlineData("int", "WhenAll(Load(Id), Load(2)).Map(both => both.Item1).Then(a => Load(a))", "")]
    [InlineData("ImmutableArray<int>", "ForEach(new[] { 1, 2 }, i => Load(i))", ".Map(items => items[0])")]
    [InlineData("int", "Using(Load(Id), a => Load(a), _ => Ok())", "")]
    [InlineData("int", "Provide(Load(Id), new Box(1))", "")]
    [InlineData("int", "Load(Id).Finally(Save())", "")]
    [InlineData("int", "Load(Id).Do(a => Save().When(a > 1))", "")]
    public async Task Generate_Should_RequireTheTypeArgument_When_AReferencedWrapperTakesAnotherOperation(
        string type,
        string child,
        string rest)
    {
        // arrange
        var test = Create($"Transaction({child}){rest}", s_leaves, isReferenced: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(
            Enumerable.Repeat("FOAM206", s_leaves.Length),
            run.GeneratorDiagnostics.Select(static issue => issue.Id));
        await AssertSameResultAsync($"Transaction<{type}>({child}){rest}", compareNotes: false);
    }

    private static async Task AssertSameResultAsync(
        string body,
        bool compareNotes = true,
        (string Name, string Execute)[]? leaves = null)
    {
        // arrange
        leaves ??= s_leaves;
        var local = Create(body, leaves, isReferenced: false);
        var referenced = Create(body, leaves, isReferenced: true);

        // act
        var expected = await RunAsync(local, isReferenced: false, compareNotes);
        var actual = await RunAsync(referenced, isReferenced: true, compareNotes);

        // assert
        Assert.Equal(5 * leaves.Length, expected.Compiled.Length);
        Assert.Equal(expected.Compiled, expected.Walked);
        Assert.Equal(expected.Compiled, actual.Compiled);
        Assert.Equal(expected.Compiled, actual.Walked);
    }

    private static async Task<(string[] Compiled, string[] Walked)> RunAsync(
        CompilationTest test,
        bool isReferenced,
        bool withNotes)
    {
        var run = test.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var context = new AssemblyLoadContext(nameof(ReferencedWrapperTests), isCollectible: true);
        try
        {
            if (isReferenced)
            {
                using var library = new MemoryStream(s_library.Value);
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

    private static string ReadMessage(Diagnostic diagnostic) => diagnostic.Id + " " + diagnostic.GetMessage();

    private static CompilationTest Create(string body, (string Name, string Execute)[] leaves, bool isReferenced)
    {
        var compositions = leaves.Select(leaf =>
            $$"""
            namespace App.{{leaf.Name}}
            {
                using static App.{{leaf.Name}}.Steps;
                [Step] public readonly partial record struct Load(int Id) { private {{leaf.Execute}} }
                [Step] public sealed partial record Work(int Id) { private IStep<int> Execute() => Load(Id).Do(_ => Save()); }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
            }

            """
        );
        var runs = leaves.Select(leaf =>
            $"await AddAsync({leaf.Name}.Run.Plan, static id => new {leaf.Name}.Run(id));\n"
        );
        var test = new CompilationTest(
            Header
                + $$"""
                using Lib;
                using App;
                using static Lib.Steps;
                using static App.Steps;

                namespace App
                {
                    public sealed record Missing(int Id);
                    public sealed record Box(int Size) { public int Total() => Size; }
                    public static class BoxExtensions { public static double Total(this Box box) => 9; }
                    [Step] public readonly partial record struct Save { private void Execute() => Lib.Log.Add("saved"); }
                    [Step] public readonly partial record struct Check { private Result<Unit> Execute() => Ok(); }
                    [Step] public readonly partial record struct Wait(int Id) { private async Task Execute() => await Task.Yield(); }
                    [Step] public readonly partial record struct GetName(int Id) { private string Execute() => "n" + Id; }
                    [Step] public readonly partial record struct FindName(int Id)
                    {
                        private string? Execute() => Id > 1 ? "n" + Id : null;
                    }
                    [Step] public readonly partial record struct GetPair(int Id)
                    {
                        private async Task<(int Left, int Right)> Execute() { await Task.Yield(); return (Id, 2); }
                    }
                    [Step] public readonly partial record struct GetBox(int Id) { private Box Execute() => new(Id); }
                    [Step] public readonly partial record struct Keep<T>(T Value) { private T Execute() => Value; }

                    public static class Host
                    {
                        public static async Task<(string[] Compiled, string[] Walked)> RunAsync(bool withNotes)
                        {
                            var compiled = new List<string>();
                            var walked = new List<string>();
                            {{string.Concat(runs)}}
                            return (compiled.ToArray(), walked.ToArray());

                            async Task AddAsync<TStep>(Plan<TStep, int> plan, Func<int, TStep> create)
                                where TStep : IStep<int>
                            {
                                foreach (var id in new[] { -1, 0, 1, 2, 3 })
                                {
                                    compiled.Add(await ReadAsync(plan, create(id)));
                                    walked.Add(await ReadAsync(plan.RewriteWithoutCompiledMethods(), create(id)));
                                }
                            }

                            async Task<string> ReadAsync<TStep>(Plan<TStep, int> plan, TStep step)
                                where TStep : IStep<int>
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
            reference: isReferenced ? MetadataReference.CreateFromImage(s_library.Value) : null);
        if (!isReferenced)
        {
            test.Add(Wrappers, "Wrappers.cs");
        }
        return test;
    }
}
