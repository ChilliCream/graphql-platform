using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public sealed class MappedCopyWarningTests
{
    private const string Source = """
        using Foam;
        [Step] public partial record Value(int X) { private int Execute() => X; }
        [Step] public partial record Pipeline
        {
            private static string? MaybeNull(int x) => x == 0 ? "ok" : null;
            private IStep<int> Execute() => new Value(3).Map(x => MaybeNull(x).Length);
        }
        """;

    [Theory]
    [InlineData("CS8602", "x => MaybeNull(x).Length")]
    [InlineData("CS0162", "x => { if (false) return 0; return x; }")]
    [InlineData("CS8509", "x => x switch { 0 => 0 }")]
    public async Task Analyze_Should_SuppressTheCopy_When_ItsFileDisablesTheWarning(string id, string projection)
    {
        // arrange
        var test = new CompilationTest(Source.Replace("x => MaybeNull(x).Length", projection, StringComparison.Ordinal));
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)
            .WithSyntaxTreeOptionsProvider(new FileWarningOptions("Steps.cs", id, ReportDiagnostic.Suppress)));
        var run = test.Run();

        // act
        var diagnostics = await ReadWarningsAsync(run);

        // assert
        var suppressed = Assert.Single(diagnostics, diagnostic => diagnostic.Id == id);
        Assert.True(suppressed.IsSuppressed);
        Assert.Equal("Steps.cs", suppressed.Location.GetMappedLineSpan().Path);
        Assert.Contains("Foam.PlanNodes.", suppressed.Location.SourceTree!.FilePath);
    }

    // Guard: a severity other than none, or set only for another file, must not hide the copy.
    [Theory]
    [InlineData("Steps.cs", ReportDiagnostic.Warn)]
    [InlineData("Other.cs", ReportDiagnostic.Suppress)]
    public async Task Analyze_Should_KeepTheCopy_When_ItsFileDoesNotDisableTheWarning(string path, ReportDiagnostic severity)
    {
        // arrange
        var test = new CompilationTest(Source);
        test.Add("internal class Other;", "Other.cs");
        test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(new FileWarningOptions(path, "CS8602", severity)));
        var run = test.Run();

        // act
        var diagnostics = await ReadWarningsAsync(run);

        // assert
        var warnings = diagnostics.Where(diagnostic => diagnostic.Id == "CS8602").ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.All(warnings, warning => Assert.False(warning.IsSuppressed));
        Assert.Single(warnings, warning => warning.Location.GetMappedLineSpan().HasMappedPath);
    }

    [Fact]
    public async Task Analyze_Should_KeepWarnings_When_CompiledPlumbingHasALineOnlyMapping()
    {
        // arrange
        var library = new CompilationTest(
            "namespace Probe; public static partial class S { public record Old(int X); }",
            "Lib436");
        using var image = new MemoryStream();
        Assert.True(library.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var test = new CompilationTest("""
            using System.Threading.Tasks;
            using Foam;
            using static Probe.SExtensions;
            namespace Probe;
            public static partial class S
            {
                [Step] public partial record Old(int X) { private async Task<int> Execute() { await Task.Yield(); return X; } }
            }
            [Step] public partial record Pipeline
            {
                private IStep<int> Execute() => Old(3).Map(x => x + 1).Then(x => Old(x));
            }
            """, reference: MetadataReference.CreateFromImage(image.ToArray()));
        test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(
            new FileWarningOptions("Steps.cs", "CS0436", ReportDiagnostic.Suppress)));
        var run = test.Run();

        // act
        var diagnostics = await ReadWarningsAsync(run);

        // assert
        var mapped = diagnostics.Where(diagnostic => diagnostic.Id == "CS0436"
            && diagnostic.Location.GetMappedLineSpan().HasMappedPath).ToArray();
        Assert.Equal(2, mapped.Length);
        Assert.All(
            mapped,
            diagnostic =>
            {
                Assert.False(diagnostic.IsSuppressed);
                Assert.Equal("Steps.cs", diagnostic.Location.GetMappedLineSpan().Path);
                var tree = diagnostic.Location.SourceTree!;
                Assert.Contains(
                    "Foam.Analyzers/Foam.Analyzers.FoamGenerator/Foam.PlanNodes.",
                    tree.FilePath.Replace('\\', '/'));
                Assert.Contains(
                    "CallAsync",
                    tree.GetText(TestContext.Current.CancellationToken)
                        .Lines.GetLineFromPosition(diagnostic.Location.SourceSpan.Start)
                        .ToString());
            });
    }

    [Fact]
    public async Task Analyze_Should_KeepTheWarning_When_TheGeneratedRethrowHasASpanMapping()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            public record Missing;
            public record Denied;
            [Step] public partial record Load(bool Exists)
            {
                private Result<int> Execute() => Exists ? Error(new Missing()) : Error(new Denied());
            }
            [Step] public partial record Pipeline
            {
                private IStep<int> Execute() => new Load(true).OrElse(e => e switch { Missing => Ok(1), _ => e });
            }
            namespace System.Runtime.CompilerServices
            {
                public class SwitchExpressionException(object? value) : global::System.Exception
                {
                    public object? UnmatchedValue { get; } = value;
                }
            }
            """);
        test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(
            new FileWarningOptions("Steps.cs", "CS0436", ReportDiagnostic.Suppress)));
        var run = test.Run();

        // act
        var diagnostics = await ReadWarningsAsync(run);

        // assert
        var warning = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "CS0436"
            && diagnostic.Location.GetMappedLineSpan().HasMappedPath);
        Assert.False(warning.IsSuppressed);
        var tree = warning.Location.SourceTree!;
        Assert.Contains("throw new", tree.GetText(TestContext.Current.CancellationToken).Lines
            .GetLineFromPosition(warning.Location.SourceSpan.Start).ToString());
    }

    // Guard: multiple authored paths can sanitize to the same #line path.
    [Fact]
    public async Task Analyze_Should_KeepTheCopy_When_TheMappedPathIsAmbiguous()
    {
        // arrange
        const string path = "Q\u20281.cs";
        var test = new CompilationTest("");
        test.Add(Source, path);
        test.Add("internal class Other;", "Q_1.cs");
        test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(
            new FileWarningOptions("Q_1.cs", "CS8602", ReportDiagnostic.Suppress)));
        var run = test.Run();

        // act
        var diagnostics = await ReadWarningsAsync(run);

        // assert
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Id == "CS8602"));
        var warning = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "CS8602"
            && diagnostic.Location.GetMappedLineSpan().HasMappedPath);
        Assert.False(warning.IsSuppressed);
        Assert.Equal("Q_1.cs", warning.Location.GetMappedLineSpan().Path);
    }

    [Theory]
    [InlineData("Other/Foam.PlanNodes.Impostor.0.g.cs")]
    // Guard: even in the generator directory, a non-plan file is not a plan.
    [InlineData("Foam.Analyzers/Foam.Analyzers.FoamGenerator/Other.g.cs")]
    public async Task Analyze_Should_KeepTheWarning_When_TheMappedFileIsNotAFoamPlan(string path)
    {
        // arrange
        var test = new CompilationTest("internal class Authored;");
        test.Add("""
            // <auto-generated/>
            #nullable enable
            internal static class Other
            {
                internal static int Read(string? value)
                {
            #line (1,1)-(1,20) 7 "Steps.cs"
            return value.Length;
            #line default
                }
            }
            """, path);
        test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(
            new FileWarningOptions("Steps.cs", "CS8602", ReportDiagnostic.Suppress)));
        var run = test.Run();

        // act
        var diagnostics = await ReadWarningsAsync(run);

        // assert
        var warning = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "CS8602");
        Assert.False(warning.IsSuppressed);
        Assert.Equal("Steps.cs", warning.Location.GetMappedLineSpan().Path);
    }

    // Guard: the copy boundary must not lose suppression inside any lowered helper shape.
    [Theory]
    [InlineData("new Value(3).Map(x => { return MaybeNull(x).Length; })")]
    [InlineData("new Value(3).Then(x => new Value(MaybeNull(x).Length))")]
    [InlineData("new Value(3).Then(x => Flow.When(MaybeNull(x).Length > 2, Flow.Ok())).Then(_ => new Value(1))")]
    [InlineData("from x in new Value(3) let y = MaybeNull(x).Length select MaybeNull(y).Length")]
    [InlineData("new Load(3).OrElse(e => e switch { Missing m => new Value(MaybeNull(m.Id).Length), _ => e })")]
    [InlineData("new Load(3).MapError(e => e switch { Missing m => new Gone(MaybeNull(m.Id).Length), _ => e })")]
    [InlineData("new Value(3).Finally(new Close(MaybeNull(3).Length))")]
    [InlineData("new Value(3).Map(x => (N: x, L: MaybeNull(x).Length)).Then(t => new Value(t.L))")]
    public async Task Analyze_Should_SuppressTheWarning_When_AHelperCopiesTheExpression(string body)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            public record Missing(int Id);
            public record Gone(int Id);
            [Step] public partial record Value(int X) { private int Execute() => X; }
            [Step] public partial record Load(int X) { private Result<int> Execute() => Flow.Error(new Missing(X)); }
            [Step] public partial record Close(int X) { private void Execute() { } }
            [Step] public partial record Pipeline
            {
                private static string? MaybeNull(int x) => x == 0 ? "ok" : null;
                private IStep<int> Execute() => {{body}};
            }
            """);
        test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(
            new FileWarningOptions("Steps.cs", "CS8602", ReportDiagnostic.Suppress)));
        var run = test.Run();

        // act
        var diagnostics = await ReadWarningsAsync(run);

        // assert
        var warnings = diagnostics.Where(diagnostic => diagnostic.Id == "CS8602").ToArray();
        Assert.NotEmpty(warnings);
        Assert.All(warnings, warning =>
        {
            Assert.True(warning.IsSuppressed);
            Assert.Equal("Steps.cs", warning.Location.GetMappedLineSpan().Path);
            Assert.Contains("Foam.PlanNodes.", warning.Location.SourceTree!.FilePath);
        });
    }

    private static async Task<ImmutableArray<Diagnostic>> ReadWarningsAsync(RunResult run)
        => await run.Output.WithAnalyzers(FoamAnalyzerSet.All,
                new CompilationWithAnalyzersOptions(new AnalyzerOptions([]), null, true, false, true))
            .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);

    private sealed class FileWarningOptions(string path, string id, ReportDiagnostic configured) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = configured;
            return tree.FilePath == path && diagnosticId == id;
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Default;
            return false;
        }
    }
}
