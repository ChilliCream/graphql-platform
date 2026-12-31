using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A wrapper can take its child after other inputs, and those can be values of earlier steps. The body compiles as a
/// composition and as plain C#, where <c>Plain.Calls</c> declares each step as a method. Both must give the same value
/// and run the same steps in the same order.
/// </summary>
public sealed class ChildInputOrderTests
{
    private const string Wrappers = """
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;
        using static Lib.SExtensions;
        namespace Lib;
        public static class Log
        {
            private static readonly List<string> s_entries = [];
            public static void Add(string entry) => s_entries.Add(entry);
            public static string Take() { var text = string.Join(", ", s_entries); s_entries.Clear(); return text; }
        }
        public sealed record Entry(int Id, string Name);
        public static partial class S
        {
            [Step] public readonly partial record struct Note(string Text) { private void Execute() => Log.Add(Text); }
            [Step] public sealed partial record Along(Entry Entry, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note("along " + Entry.Name).Then(Next);
            }
            [Step] public sealed partial record Direct(Entry Entry, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Next;
            }
            [Step] public sealed partial record Tagged(Entry Entry, string Tag, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note(Tag + " " + Entry.Name).Then(Next);
            }
            [Step] public sealed partial record Between(Entry Left, Entry Right, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note(Left.Name + " " + Right.Name).Then(Next);
            }
            [Step] public sealed partial record Wide(long Value, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note("wide " + Value).Then(Next);
            }
            [Step] public sealed partial record Labeled(string? Text, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note("label " + Text).Then(Next);
            }
            [Step] public sealed partial record Around<T>(Entry Entry, IStep<T> Next)
            {
                private IStep<T> Execute() => Note("around " + Entry.Name).Then(Next);
            }
        }
        """;

    private static readonly Lazy<byte[]> s_library = new(static () =>
    {
        var run = new CompilationTest(Wrappers, "Library").Run();
        run.AssertValid();
        return Emit(run).ToArray();
    });

    [Theory]
    [InlineData("from e in GetEntry(Id) where Along(e, Check(Id)) select e.Name", "e4: get 4, along e4, check 4")]
    [InlineData("from e in GetEntry(Id) from _ in Along(e, Check(Id)) select e.Name", "e4: get 4, along e4, check 4")]
    [InlineData("from e in GetEntry(Id) where Direct(e, Check(Id)) select e.Name", "e4: get 4, check 4")]
    [InlineData(
        "from e in GetEntry(Id) where Along(entry: e, next: Check(Id)) select e.Name",
        "e4: get 4, along e4, check 4")]
    [InlineData(
        "from e in GetEntry(Id) where Tagged(e, \"tag\", Check(Id)) select e.Name",
        "e4: get 4, tag e4, check 4")]
    [InlineData(
        "from e in GetEntry(Id) from f in GetEntry(e.Id + 1) where Between(e, f, Check(f.Id)) select e.Name + f.Name",
        "e4e5: get 4, get 5, e4 e5, check 5")]
    [InlineData(
        "from e in GetEntry(Id) let next = e.Id + 1 where Wide(next, Check(next)) select e.Name + next",
        "e45: get 4, wide 5, check 5")]
    [InlineData(
        "from e in GetEntry(Id) where Labeled(e.Id > 9 ? e.Name : null, Check(Id)) select e.Name",
        "e4: get 4, label , check 4")]
    [InlineData(
        "from e in GetEntry(Id) where Along(e, from a in GetNumber(Id) from u in Check(a) select u) select e.Name",
        "e4: get 4, along e4, number 4, check 40")]
    [InlineData(
        "from e in GetEntry(Id) from n in Around(e, GetNumber(e.Id)) select e.Name + n",
        "e440: get 4, around e4, number 4")]
    [InlineData(
        "from e in GetEntry(Id) from n in Around(e, from a in GetNumber(Id) from b in GetNumber(a) select a + b) "
            + "select e.Name + n",
        "e4440: get 4, around e4, number 4, number 40")]
    [InlineData("GetEntry(Id).Then(e => Along(e, Check(Id))).Map(_ => \"done\")", "done: get 4, along e4, check 4")]
    [InlineData(
        "Ok(Id).Then(x => GetEntry(x)).Then(e => Around(e, GetNumber(Id))).Map(n => \"n\" + n)",
        "n40: get 4, around e4, number 4")]
    public async Task Generate_Should_RunTheStepsOfPlainCSharp_When_AVariableStandsBeforeTheChild(
        string body,
        string expected)
    {
        // arrange
        var local = Create(body, isReferenced: false);
        var referenced = Create(body, isReferenced: true);

        // act
        var inOneProject = await RunAsync(local, isReferenced: false);
        var inTwoProjects = await RunAsync(referenced, isReferenced: true);

        // assert
        Assert.Equal([expected, expected, expected], inOneProject);
        Assert.Equal([expected, expected, expected], inTwoProjects);
    }

    private static async Task<string[]> RunAsync(CompilationTest test, bool isReferenced)
    {
        var run = test.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var context = new AssemblyLoadContext(nameof(ChildInputOrderTests), isCollectible: true);
        try
        {
            if (isReferenced)
            {
                using var library = new MemoryStream(s_library.Value);
                context.LoadFromStream(library);
            }
            using var image = Emit(run);
            var host = context.LoadFromStream(image).GetType("Host", throwOnError: true)!;
            return await (Task<string[]>)host.GetMethod("RunAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static MemoryStream Emit(RunResult run)
    {
        var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        return image;
    }

    private static CompilationTest Create(string body, bool isReferenced)
    {
        var test = new CompilationTest(
            $$"""
            using System; using System.Threading.Tasks; using Foam; using Lib;
            public static class Host
            {
                public static async Task<string[]> RunAsync()
                {
                    var plan = App.Report.Plan;
                    var step = new App.Report(4);
                    return
                    [
                        new Plain.Report(4).Execute().Run() + ": " + Log.Take(),
                        (await StepRuntime.Default.RunAsync(plan, step, default)).Value + ": " + Log.Take(),
                        (await StepRuntime.Default.RunAsync(plan.RewriteWithoutCompiledMethods(), step, default)).Value
                            + ": " + Log.Take()
                    ];
                }
            }
            namespace App
            {
                using static Foam.Flow; using static App.SExtensions; using static Lib.SExtensions;
                public static partial class S
                {
                    [Step] public readonly partial record struct GetEntry(int Id)
                    {
                        private async Task<Entry> Execute() { await Task.Yield(); Log.Add($"get {Id}"); return new(Id, "e" + Id); }
                    }
                    [Step] public readonly partial record struct GetNumber(int Id)
                    {
                        private int Execute() { Log.Add($"number {Id}"); return Id * 10; }
                    }
                    [Step] public readonly partial record struct Check(int Id)
                    {
                        private Result<Unit> Execute() { Log.Add($"check {Id}"); return Ok(); }
                    }
                }
                [Step] public sealed partial record Report(int Id)
                {
                    private IStep<string> Execute() => {{body}};
                }
            }
            namespace Plain
            {
                using static Plain.Calls;
                public sealed record Call<T>(Func<T> Run);
                public static class Calls
                {
                    public static Call<Entry> GetEntry(int id) => Add($"get {id}", () => new Entry(id, "e" + id));
                    public static Call<int> GetNumber(int id) => Add($"number {id}", () => id * 10);
                    public static Call<Unit> Check(int id) => Add($"check {id}", () => default(Unit));
                    public static Call<Unit> Along(Entry entry, Call<Unit> next) => Add("along " + entry.Name, next.Run);
                    public static Call<Unit> Direct(Entry entry, Call<Unit> next) => next;
                    public static Call<Unit> Tagged(Entry entry, string tag, Call<Unit> next)
                        => Add(tag + " " + entry.Name, next.Run);
                    public static Call<Unit> Between(Entry left, Entry right, Call<Unit> next)
                        => Add(left.Name + " " + right.Name, next.Run);
                    public static Call<Unit> Wide(long value, Call<Unit> next) => Add("wide " + value, next.Run);
                    public static Call<Unit> Labeled(string? text, Call<Unit> next) => Add("label " + text, next.Run);
                    public static Call<T> Around<T>(Entry entry, Call<T> next) => Add("around " + entry.Name, next.Run);
                    public static Call<T> Ok<T>(T value) => new(() => value);
                    public static Call<R> Then<T, R>(this Call<T> call, Func<T, Call<R>> next)
                        => new(() => next(call.Run()).Run());
                    public static Call<R> Map<T, R>(this Call<T> call, Func<T, R> next) => new(() => next(call.Run()));
                    public static Call<R> Select<T, R>(this Call<T> call, Func<T, R> next) => call.Map(next);
                    public static Call<T> Where<T>(this Call<T> call, Func<T, Call<Unit>> next)
                        => call.Then(value => next(value).Map(_ => value));
                    public static Call<R> SelectMany<T, M, R>(this Call<T> call, Func<T, Call<M>> next, Func<T, M, R> select)
                        => call.Then(value => next(value).Map(other => select(value, other)));
                    private static Call<T> Add<T>(string text, Func<T> run) => new(() => { Log.Add(text); return run(); });
                }
                public sealed record Report(int Id)
                {
                    public Call<string> Execute() => {{body}};
                }
            }
            """,
            reference: isReferenced ? MetadataReference.CreateFromImage(s_library.Value) : null);
        if (!isReferenced)
        {
            test.Add(Wrappers, "Wrappers.cs");
        }
        return test;
    }
}
