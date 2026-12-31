using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Microsoft.CodeAnalysis.IncrementalStepRunReason;

namespace Foam.Analyzers.Tests;

public class DeclarationCacheTests
{
    private const string Wrapper = """
        using Foam;
        namespace CacheCases;

        [Step]
        public sealed partial record Observe<TValue>(IStep<TValue> Next) : WithChild<TValue>
        {
            private IStep<TValue> Execute() => Next;
        }
        """;

    private const string Leaf = """
        using Foam;
        namespace CacheCases;

        public static partial class S
        {
            [Step]
            public partial record Leaf(int Value = 1)
            {
                private Result<int> Execute() => Flow.Ok(Value);
            }
        }
        """;

    private const string ObserverPlan = "Foam.PlanNodes.CacheCases.Observe.1.g.cs";
    private const string ObserverSource = "Foam.Root.CacheCases.Observe.g.cs";
    private const string LeafSource = "Foam.Leaf.CacheCases.S.Leaf.g.cs";

    [Fact]
    public async Task Generate_Should_RefreshTheDeclaration_When_ABaseMemberSuppressesPositionalStorage()
    {
        // arrange
        const string beforeBase = "namespace CacheCases; public record WithChild<TValue>;";
        const string editedBase = """
            using Foam;
            namespace CacheCases;
            public record WithChild<TValue>
            {
                public IStep<TValue> Next { get; } = default!;
            }
            """;
        var test = new CompilationTest(Wrapper);
        test.Add(beforeBase, "Base.cs");
        test.Add(Leaf, "Leaf.cs");
        var before = test.Run();
        var sibling = test.Fork();
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        test.Replace("Base.cs", editedBase);
        sibling.Replace("Leaf.cs", Leaf.Replace("Flow.Ok(Value)", "Flow.Ok(Value + 1)", StringComparison.Ordinal));
        var runs = await Task.WhenAll(Task.Run(test.Run, cancellationToken), Task.Run(sibling.Run, cancellationToken));
        var edited = runs[0];
        var siblingRun = runs[1];
        await AssertMatchesFreshAsync(test, edited);
        test.Replace("Base.cs", beforeBase);
        var restored = test.Run();

        // assert
        // Adding or removing the inherited member changes the declaration surface; editing only a body does not.
        Assert.Equal(1, edited.Count("Foam.InspectionCache", Modified));
        Assert.Equal(1, siblingRun.Count("Foam.InspectionCache", Cached));
        Assert.Equal(1, restored.Count("Foam.InspectionCache", Modified));
        Assert.Equal(1, edited.Count("Foam.Leaf.Sources", Cached));
        Assert.Equal(1, siblingRun.Count("Foam.Root.Sources", Cached));
        Assert.Equal([LeafSource, ObserverPlan, ObserverSource], SourceNames(before));
        Assert.Equal([LeafSource], SourceNames(edited));
        Assert.Equal([LeafSource, ObserverPlan, ObserverSource], SourceNames(siblingRun));
        Assert.Equal([LeafSource, ObserverPlan, ObserverSource], SourceNames(restored));
        Assert.Equal("FOAM104", Assert.Single(edited.GeneratorDiagnostics).Id);
        foreach (var run in new[] { before, siblingRun, restored })
        {
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
        }
        await AssertMatchesFreshAsync(sibling, siblingRun);
        await AssertMatchesFreshAsync(test, restored);
    }

    [Fact]
    public async Task Generate_Should_RefreshTheFactoryDefault_When_AConstantInAnotherFileChanges()
    {
        // arrange
        var test = new CompilationTest(Leaf.Replace("Value = 1", "Value = Defaults.Value", StringComparison.Ordinal));
        test.Add("namespace CacheCases; public static class Defaults { public const int Value = 10; }", "Defaults.cs");
        var before = test.Run();

        // act
        test.Replace("Defaults.cs",
            "namespace CacheCases; public static class Defaults { public const int Value = 20; }");
        var edited = test.Run();

        // assert
        Assert.Equal((10, 20), (ReadDefault(before), ReadDefault(edited)));
        Assert.Equal(1, edited.Count("Foam.InspectionCache", Modified));
        await AssertMatchesFreshAsync(test, edited);
        await edited.GetSnapshot(previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);

        static object? ReadDefault(RunResult result)
            => (
                (IMethodSymbol)
                    result.Output.GetTypeByMetadataName("CacheCases.SExtensions")!.GetMembers("Leaf").Single())
                .Parameters.Single()
                .ExplicitDefaultValue;
    }

    [Fact]
    public async Task Generate_Should_RebindTheFactoryDefault_When_PreprocessorSymbolsChange()
    {
        // arrange
        const string defaults = """
            namespace CacheCases;
            public static class Defaults
            {
            #if FEATURE
                public const int Value = 42;
            #else
                public const int Value = 1;
            #endif
            }
            """;
        var test = new CompilationTest(Leaf.Replace("Value = 1", "Value = Defaults.Value", StringComparison.Ordinal));
        test.Add(defaults, "Defaults.cs");
        test.Run().AssertValid();
        var defaultsTree = test.Compilation.SyntaxTrees.Single(tree => tree.FilePath == "Defaults.cs");
        var options = (CSharpParseOptions)defaultsTree.Options;

        // act
        test.SetParseOptions("Defaults.cs", options.WithPreprocessorSymbols("FEATURE"));
        var edited = test.Run();

        // assert
        var factories = edited.Output.GetTypeByMetadataName("CacheCases.SExtensions")!;
        var factory = (IMethodSymbol)factories.GetMembers("Leaf").Single();
        Assert.Equal(42, factory.Parameters.Single().ExplicitDefaultValue);
        Assert.Equal(1, edited.Count("Foam.InspectionCache", Modified));
        await AssertMatchesFreshAsync(test, edited);
    }

    [Fact]
    public async Task Generate_Should_RefreshTheDiagnosticLocation_When_ADeclarationFileIsRenamed()
    {
        // arrange
        var test = new CompilationTest(Leaf);
        var invalid = Leaf.Replace("partial record Leaf", "record Invalid", StringComparison.Ordinal);
        test.Add(invalid, "Original.cs");
        test.Run();

        // act
        test.Remove("Original.cs");
        test.Add(invalid, "Renamed.cs");
        var edited = test.Run();

        // assert
        var diagnostic = Assert.Single(edited.GeneratorDiagnostics);
        Assert.Equal("FOAM101", diagnostic.Id);
        Assert.Equal(
            "'Invalid' has an invalid step declaration. Found 'public record Invalid(int Value = 1)'. "
                + "Declare it as a concrete partial record: 'partial record Invalid(int Value = 1)'. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam101 or docs/diagnostics/foam101.md in the Foam package.",
            diagnostic.GetMessage());
        Assert.Equal(["Renamed.cs"], edited.GeneratorDiagnostics
            .Select(static diagnostic => diagnostic.Location.GetLineSpan().Path));
        Assert.Equal(1, edited.Count("Foam.InspectionCache", Modified));
        await AssertMatchesFreshAsync(test, edited);
    }

    [Fact]
    public async Task Generate_Should_RefreshCompilerDiagnostics_When_NullabilityChanges()
    {
        // arrange
        var test = new CompilationTest(Leaf);
        test.Add("internal static class Other { public static string GetName() => null; }", "Other.cs");
        var before = test.Run();

        // act
        test.SetOptions(test.Compilation.Options.WithNullableContextOptions(NullableContextOptions.Disable));
        var edited = test.Run();

        // assert
        Assert.Equal([("CS8603", "Possible null reference return.")], DiagnosticMessages(CompilerIssues(before)));
        Assert.Empty(CompilerIssues(edited));
        Assert.Equal(1, edited.Count("Foam.InspectionCache", Modified));
        await AssertMatchesFreshAsync(test, edited);

        static IEnumerable<Diagnostic> CompilerIssues(RunResult run)
            => run.Output.GetDiagnostics()
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public async Task Generate_Should_RebindTheFactoryContract_When_AReferenceChanges()
    {
        // arrange
        const string source = """
            using Foam;
            using CacheCases;
            namespace Consumer;

            [Step]
            public partial record Read
            {
                private IStep<int> Execute() => CacheCases.S.Leaf();
            }
            """;
        var provider =
            Leaf.Replace("Flow.Ok(Value)", "Flow.Error(new Missing())", StringComparison.Ordinal)
            + "\npublic record Missing;\npublic record Gone;";
        var original = new CompilationTest(provider, "Provider").Run().EmitReference(metadataOnly: true);
        var editedProvider = provider.Replace("new Missing()", "new Gone()", StringComparison.Ordinal);
        var replacement = new CompilationTest(editedProvider, "Provider")
            .Run().EmitReference(metadataOnly: true);
        var test = new CompilationTest(source, reference: original);
        test.Run().AssertValid();

        // act
        test.ReplaceReference(original, replacement);
        var edited = test.Run();

        // assert
        Assert.Equal(
            ["CacheCases.Gone"],
            edited
                .Output.GetTypeByMetadataName("Consumer.Read+Error")!
                .GetUnionCaseFactories()
                .SelectMany(static constructor => constructor.Parameters)
                .Select(static parameter => parameter.Type.ToDisplayString()));
        Assert.Equal(1, edited.Count("Foam.InspectionCache", Modified));
        await AssertMatchesFreshAsync(test, edited);
    }

    [Fact]
    public async Task Generate_Should_RecoverAfterCancellation_When_AnIncompleteBodyIsRepaired()
    {
        // arrange
        var test = new CompilationTest(Leaf);
        test.Run().AssertValid();
        test.Replace("Steps.cs", Leaf.Replace("Flow.Ok(Value)", "Flow.Ok(Value", StringComparison.Ordinal));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // act
        var error = Record.Exception(() => test.RunWithCancellation(cancellation.Token));
        var broken = test.Run();
        await AssertMatchesFreshAsync(test, broken);
        test.Replace("Steps.cs", Leaf);
        var repaired = test.Run();

        // assert
        Assert.IsType<OperationCanceledException>(error, exactMatch: false);
        Assert.Equal([("CS1026", ") expected")],
            DiagnosticMessages(broken.Output.GetParseDiagnostics(TestContext.Current.CancellationToken)));
        Assert.Equal([LeafSource], SourceNames(repaired));
        Assert.Empty(await repaired.AnalyzeAsync());
        await AssertMatchesFreshAsync(test, repaired);
    }

    private static async Task AssertMatchesFreshAsync(CompilationTest test, RunResult edited)
    {
        var fresh = test.RunFresh();
        Assert.Equal(SourceFiles(fresh), SourceFiles(edited));
        Assert.Equal(ReadDiagnostics(fresh.GeneratorDiagnostics), ReadDiagnostics(edited.GeneratorDiagnostics));
        Assert.Equal(ReadDiagnostics(await fresh.AnalyzeAsync()), ReadDiagnostics(await edited.AnalyzeAsync()));
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Equal(ReadDiagnostics(fresh.Output.GetDiagnostics(cancellationToken)),
            ReadDiagnostics(edited.Output.GetDiagnostics(cancellationToken)));

        static IEnumerable<(string Hint, string Source)> SourceFiles(RunResult run)
            => run.Result.GeneratedSources.Select(static source => (source.HintName, source.SourceText.ToString()));

        static IEnumerable<string> ReadDiagnostics(IEnumerable<Diagnostic> diagnostics)
            => diagnostics.Select(static diagnostic =>
                $"{diagnostic.Location.GetMappedLineSpan()} {diagnostic.Location.GetLineSpan()} "
                + $"{diagnostic.Location.SourceSpan} {diagnostic.Location.Kind} {diagnostic.Severity} "
                + $"{diagnostic.Id} {diagnostic.WarningLevel} {diagnostic.IsSuppressed} "
                + diagnostic.GetMessage(CultureInfo.InvariantCulture) + " "
                + string.Join(", ", diagnostic.AdditionalLocations.Select(static location =>
                    $"{location.GetLineSpan()} {location.SourceSpan} {location.Kind}")))
                .Order(StringComparer.Ordinal);
    }

    private static IEnumerable<string> SourceNames(RunResult run)
        => run.Result.GeneratedSources.Select(static source => source.HintName).Order(StringComparer.Ordinal);

    private static IEnumerable<(string Id, string Message)> DiagnosticMessages(IEnumerable<Diagnostic> diagnostics)
        => diagnostics.Select(static diagnostic =>
            (diagnostic.Id, diagnostic.GetMessage(CultureInfo.InvariantCulture)));
}
