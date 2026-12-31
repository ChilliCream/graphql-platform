using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A step can return a value that may be null, and a wrapper can take that value beside its child. The generated code
/// compiles without a warning that the authored code does not have, also when the steps come from another project. Each
/// body runs with the id 4, for which the steps find nothing, and with the id 12.
/// </summary>
public sealed class NullableStepValueTests
{
    private const string Library = """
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
        public sealed record Entry(int Id, string? Note);
        public static partial class S
        {
            [Step] public readonly partial record struct FindName(int Id) { private string? Execute() => Id > 9 ? "n" + Id : null; }
            [Step] public readonly partial record struct FindNumber(int Id) { private int? Execute() => Id > 9 ? Id : null; }
            [Step] public readonly partial record struct FindEntry(int Id) { private Entry? Execute() => Id > 9 ? new(Id, "e" + Id) : null; }
            [Step] public readonly partial record struct GetNames(int Id) { private List<string?> Execute() => [Id > 9 ? "n" + Id : null]; }
            [Step] public readonly partial record struct Note(string Text) { private void Execute() => Log.Add(Text); }
            [Step] public sealed partial record Labeled(string? Label, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note("label " + (Label ?? "null")).Then(Next);
            }
            [Step] public sealed partial record After(IStep<Unit> Next, string? Label)
            {
                private IStep<Unit> Execute() => Note("after " + (Label ?? "null")).Then(Next);
            }
            [Step] public sealed partial record Sized(int? Size, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note("size " + (Size ?? -1)).Then(Next);
            }
            [Step] public sealed partial record Listed(List<string?> Names, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note("first " + (Names[0] ?? "null")).Then(Next);
            }
            [Step] public sealed partial record Noted(Entry? Entry, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => Note("entry " + (Entry?.Note ?? "null")).Then(Next);
            }
            [Step] public sealed partial record Titled(string Title, IStep<int> Next)
            {
                private IStep<int> Execute() => Note("title " + Title).Then(Next);
            }
            [Step] public sealed partial record Around<T>(string? Label, IStep<T> Next)
            {
                private IStep<T> Execute() => Note("around " + (Label ?? "null")).Then(Next);
            }
        }
        """;

    private static readonly Lazy<byte[]> s_library = new(static () =>
    {
        var run = new CompilationTest(Library, "Library").Run();
        run.AssertValid();
        return Emit(run).ToArray();
    });

    [Theory]
    [InlineData(
        "string?",
        "from s in FindName(Id) where Labeled(s, Check(Id)) select s",
        "null: label null, check 4", "n12: label n12, check 12")]
    [InlineData(
        "string?",
        "from s in FindName(Id) where After(Check(Id), s) select s",
        "null: after null, check 4", "n12: after n12, check 12")]
    [InlineData(
        "string",
        "from s in FindName(Id) let t = s where Labeled(t, Check(Id)) select t ?? \"none\"",
        "none: label null, check 4", "n12: label n12, check 12")]
    [InlineData(
        "int?",
        "from n in FindNumber(Id) where Sized(n, Check(Id)) select n",
        "null: size -1, check 4", "12: size 12, check 12")]
    [InlineData(
        "int",
        "from names in GetNames(Id) where Listed(names, Check(Id)) select names.Count",
        "1: first null, check 4", "1: first n12, check 12")]
    [InlineData(
        "int",
        "from e in FindEntry(Id) where Noted(e, Check(Id)) select e?.Id ?? 0",
        "0: entry null, check 4", "12: entry e12, check 12")]
    [InlineData(
        "int",
        "from s in FindName(Id) from n in Around(s, Count(Id)) select n",
        "4: around null, count 4", "12: around n12, count 12")]
    [InlineData(
        "int",
        "FindName(Id).Then(s => Around(s, Count(Id)))",
        "4: around null, count 4", "12: around n12, count 12")]
    [InlineData(
        "string?",
        "FindName(Id).Map(s => s?.Trim()).Then(t => Around(t, FindName(Id)))",
        "null: around null", "n12: around n12")]
    [InlineData(
        "int",
        "FindName(Id).Then(s => s is null ? Titled(\"none\", Count(Id)) : Titled(s, Count(Id)))",
        "4: title none, count 4", "12: title n12, count 12")]
    [InlineData(
        "int",
        "FindName(Id).Then(s => s is { } t ? Titled(t, Count(Id)) : Titled(\"none\", Count(Id)))",
        "4: title none, count 4", "12: title n12, count 12")]
    [InlineData(
        "int",
        "FindEntry(Id).Then(e => e?.Note is null ? Titled(\"none\", Count(Id)) : Titled(e.Note, Count(Id)))",
        "4: title none, count 4", "12: title e12, count 12")]
    public async Task Generate_Should_CompileWithoutWarnings_When_AWrapperTakesAValueThatMayBeNull(
        string type,
        string body,
        string withoutValue,
        string withValue)
    {
        // arrange
        var local = Create(type, body, isReferenced: false);
        var referenced = Create(type, body, isReferenced: true);

        // act
        var inOneProject = await RunAsync(local, isReferenced: false);
        var inTwoProjects = await RunAsync(referenced, isReferenced: true);

        // assert
        Assert.Equal([withoutValue, withoutValue, withValue, withValue], inOneProject);
        Assert.Equal([withoutValue, withoutValue, withValue, withValue], inTwoProjects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_KeepOnlyTheAuthoredWarning_When_TheInputDoesNotAcceptNull(bool isReferenced)
    {
        // arrange
        var test = Create("int", "FindName(Id).Then(s => Titled(s, Count(Id)))", isReferenced);

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity >= DiagnosticSeverity.Warning).ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var authored = Assert.Single(diagnostics, d => run.Input.ContainsSyntaxTree(d.Location.SourceTree));
        var copied = Assert.Single(diagnostics, d => !run.Input.ContainsSyntaxTree(d.Location.SourceTree));
        Assert.Equal("CS8604", authored.Id);
        Assert.Equal("CS8604", copied.Id);
        Assert.Equal(authored.Location.GetMappedLineSpan().Span, copied.Location.GetMappedLineSpan().Span);
    }

    private static async Task<string[]> RunAsync(CompilationTest test, bool isReferenced)
    {
        var run = test.Run();
        run.AssertValid();
        var context = new AssemblyLoadContext(nameof(NullableStepValueTests), isCollectible: true);
        try
        {
            if (isReferenced)
            {
                using var library = new MemoryStream(s_library.Value);
                context.LoadFromStream(library);
            }
            using var image = Emit(run);
            var host = context.LoadFromStream(image).GetType("App.Host", throwOnError: true)!;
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

    private static CompilationTest Create(string type, string body, bool isReferenced)
    {
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using Lib;
            using static App.SExtensions;
            using static Foam.Flow;
            using static Lib.SExtensions;
            namespace App;
            public static class Host
            {
                public static async Task<string[]> RunAsync()
                {
                    var plan = Report.Plan;
                    var walked = plan.RewriteWithoutCompiledMethods();
                    return
                    [
                        Show((await StepRuntime.Default.RunAsync(plan, new Report(4), default)).Value),
                        Show((await StepRuntime.Default.RunAsync(walked, new Report(4), default)).Value),
                        Show((await StepRuntime.Default.RunAsync(plan, new Report(12), default)).Value),
                        Show((await StepRuntime.Default.RunAsync(walked, new Report(12), default)).Value)
                    ];
                }
                private static string Show(object? value) => (value ?? "null") + ": " + Log.Take();
            }
            public static partial class S
            {
                [Step] public readonly partial record struct Check(int Id)
                {
                    private Result<Unit> Execute() { Log.Add($"check {Id}"); return Ok(); }
                }
                [Step] public readonly partial record struct Count(int Id)
                {
                    private int Execute() { Log.Add($"count {Id}"); return Id; }
                }
            }
            [Step] public sealed partial record Report(int Id)
            {
                private IStep<{{type}}> Execute() => {{body}};
            }
            """,
            reference: isReferenced ? MetadataReference.CreateFromImage(s_library.Value) : null);
        if (!isReferenced)
        {
            test.Add(Library, "Library.cs");
        }
        return test;
    }
}
