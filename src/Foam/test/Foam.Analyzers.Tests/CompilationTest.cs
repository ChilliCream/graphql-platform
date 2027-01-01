using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using HotChocolate.Types.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

internal sealed class CompilationTest
{
    private static readonly CSharpParseOptions s_options = new(LanguageVersion.CSharp15);
    private static readonly MetadataReference[] s_references = CreateReferences();
    private static readonly MetadataReference s_resilience =
        MetadataReference.CreateFromFile(typeof(Resilience.Schedule).Assembly.Location);
    private static readonly MetadataReference s_testing =
        MetadataReference.CreateFromFile(typeof(Testing.CallLog).Assembly.Location);
    private static readonly Lazy<MetadataReference[]> s_mocha = new(() =>
        new[]
        {
            typeof(Mocha.Mediator.IMediatorHostBuilder),
            typeof(Mocha.Mediator.ISender),
            typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection)
        }.Select(static t => MetadataReference.CreateFromFile(t.Assembly.Location)).ToArray());
    private static readonly Lazy<MetadataReference[]> s_hotChocolate = new(CreateHotChocolateReferences);
    private static readonly Lazy<MetadataReference[]> s_aspNetCore = new(CreateAspNetCoreReferences);

    private readonly CSharpParseOptions _parseOptions;
    private readonly bool _withHotChocolate;
    private readonly bool _withImplementationOutput;
    private readonly string? _projectReferences;
    private GeneratorDriver _driver;

    public CompilationTest(
        string source,
        string name = "Consumer",
        MetadataReference? reference = null,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary,
        bool withResilience = false,
        bool withMocha = false,
        bool withHotChocolate = false,
        bool withTesting = false,
        bool withRuntimeAsync = false,
        bool withImplementationOutput = false,
        string? projectReferences = null,
        LanguageVersion languageVersion = LanguageVersion.CSharp15,
        bool withAspNetCore = false)
    {
        var options = s_options.WithLanguageVersion(languageVersion);
        _parseOptions = withRuntimeAsync ? options.WithFeatures([new("runtime-async", "on")]) : options;
        _withHotChocolate = withHotChocolate;
        _withImplementationOutput = withImplementationOutput;
        _projectReferences = projectReferences;
        var references = reference is null ? s_references : s_references.Append(reference);
        if (withResilience)
        {
            references = references.Append(s_resilience);
        }
        if (withMocha)
        {
            references = references.Concat(s_mocha.Value);
        }
        if (withHotChocolate)
        {
            references = references.Concat(s_hotChocolate.Value);
        }
        if (withTesting)
        {
            references = references.Append(s_testing);
        }
        if (withAspNetCore)
        {
            references = references.Concat(s_aspNetCore.Value);
        }
        Compilation = CSharpCompilation.Create(
            name,
            [Parse(source, "Steps.cs")],
            references,
            new CSharpCompilationOptions(outputKind,
                nullableContextOptions: NullableContextOptions.Enable, deterministic: true));
        _driver = CreateDriver();
    }

    private CompilationTest(CompilationTest original)
    {
        _parseOptions = original._parseOptions;
        Compilation = original.Compilation;
        _driver = original._driver;
        _withHotChocolate = original._withHotChocolate;
        _withImplementationOutput = original._withImplementationOutput;
        _projectReferences = original._projectReferences;
    }

    public CompilationTest Fork() => new(this);

    private GeneratorDriver CreateDriver()
        => CSharpGeneratorDriver.Create(
            _withHotChocolate
                ? [new FoamGenerator().AsSourceGenerator(), new GraphQLServerGenerator().AsSourceGenerator()]
                : [new FoamGenerator().AsSourceGenerator()],
            parseOptions: _parseOptions,
            optionsProvider: _projectReferences is null
                ? null
                : new BuildPropertyOptions("FoamProjectReferences", _projectReferences),
            driverOptions: new GeneratorDriverOptions(
                _withImplementationOutput
                    ? IncrementalGeneratorOutputKind.None
                    : IncrementalGeneratorOutputKind.Implementation,
                true));

    public CSharpCompilation Compilation { get; private set; }

    public void AddGenerator(IIncrementalGenerator generator)
        => _driver = _driver.AddGenerators([generator.AsSourceGenerator()]);

    public void Add(string source, string path)
        => Compilation = Compilation.AddSyntaxTrees(Parse(source, path));

    public void Remove(string path)
        => Compilation = Compilation.RemoveSyntaxTrees(Compilation.SyntaxTrees.Single(t => t.FilePath == path));

    public void Replace(string path, string source)
    {
        var existing = Compilation.SyntaxTrees.Single(t => t.FilePath == path);
        Compilation = Compilation.ReplaceSyntaxTree(existing, Parse(source, path));
    }

    public void ReplaceReference(MetadataReference before, MetadataReference after)
        => Compilation = Compilation.ReplaceReference(before, after);

    public void AddReference(MetadataReference reference)
        => Compilation = Compilation.AddReferences(reference);

    public void RemoveReference(MetadataReference reference) => Compilation = Compilation.RemoveReferences(reference);

    public void SetOptions(CSharpCompilationOptions options)
        => Compilation = Compilation.WithOptions(options);

    public void SetParseOptions(string path, CSharpParseOptions options)
    {
        var tree = Compilation.SyntaxTrees.Single(tree => tree.FilePath == path);
        var cancellationToken = TestContext.Current.CancellationToken;
        var replacement = CSharpSyntaxTree.ParseText(
            tree.GetText(cancellationToken), options, path, cancellationToken);
        Compilation = Compilation.ReplaceSyntaxTree(tree, replacement);
    }

    public RunResult Run() => RunWithCancellation(TestContext.Current.CancellationToken);

    public RunResult Run(bool allowAuthoredErrors)
        => RunDriver(ref _driver, TestContext.Current.CancellationToken, allowAuthoredErrors);

    public RunResult RunWithCancellation(CancellationToken cancellationToken)
        => RunDriver(ref _driver, cancellationToken);

    public RunResult RunFresh()
    {
        var driver = CreateDriver();
        return RunDriver(ref driver, TestContext.Current.CancellationToken);
    }

    private RunResult RunDriver(ref GeneratorDriver driver, CancellationToken cancellationToken, bool allowAuthoredErrors = false)
    {
        driver = driver.RunGeneratorsAndUpdateCompilation(
            Compilation, out var output, out var diagnostics, cancellationToken);
        var results = driver.GetRunResult().Results;
        if (results.FirstOrDefault(static result => result.Exception is not null).Exception is { } exception)
        {
            throw new InvalidOperationException("Generator failed.", exception);
        }
        var run = results.Single(static result => result.Generator.GetGeneratorType() == typeof(FoamGenerator));
        var rejectedPlans = run.TrackedSteps.TryGetValue("Foam.PlanFile", out var files)
            ? files
                .SelectMany(static step => step.Outputs)
                .Where(static output => output.Reason != IncrementalStepRunReason.Removed)
                .Select(static output => ((PlanNodeEmissionInfo Emission, string Hint))output.Value)
                .Where(static file => file.Emission is { Text: null, RejectedText: not null })
                .ToDictionary(static file => file.Hint, static file => file.Emission, StringComparer.Ordinal)
            : [];
        // Location is null, against its annotation, for some errors that Roslyn finds in broken code.
        var errors = allowAuthoredErrors ? diagnostics.AddRange(output.GetDiagnostics(cancellationToken)
            .Where(diagnostic => diagnostic.Location?.SourceTree is { } tree && Compilation.ContainsSyntaxTree(tree))) : diagnostics;
        foreach (var rejected in run.GeneratedSources.Where(static source =>
            source.HintName.StartsWith("Foam.RejectedPlan.", StringComparison.Ordinal)))
        {
            var plan = rejectedPlans[rejected.HintName];
            if (plan.IsBlockedByReportedError)
            {
                Assert.Contains(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.IsSuppressed);
                continue;
            }
            var composition = plan.Step.DisplayName.Replace("@", "", StringComparison.Ordinal);
            Assert.Contains(
                errors,
                diagnostic =>
                    diagnostic.Severity == DiagnosticSeverity.Error
                    && (
                        diagnostic.Properties.TryGetValue("foam.composition", out var owner)
                            ? string.Equals(
                                owner?.Replace("@", "", StringComparison.Ordinal),
                                composition,
                                StringComparison.Ordinal)
                            : IsBindingErrorOnComposition(diagnostic, plan.Step, composition)));
        }
        return new(Compilation, (CSharpCompilation)output, run, diagnostics);

        bool IsBindingErrorOnComposition(Diagnostic diagnostic, StepIdentityInfo step, string composition)
        {
            if (!Errors.IsPlanBindingError(diagnostic.Id) && diagnostic.Id != Errors.CyclicDependency.Id
                && !(allowAuthoredErrors && diagnostic.Location.SourceTree is { } authored && Compilation.ContainsSyntaxTree(authored)))
            {
                return false;
            }

            var span = diagnostic.Location.SourceSpan;
            foreach (var tree in Compilation.SyntaxTrees)
            {
                if (tree.FilePath != diagnostic.Location.GetLineSpan().Path || span.End > tree.Length)
                {
                    continue;
                }
                var syntax = tree.GetRoot(cancellationToken).FindToken(span.Start).Parent;
                var record = syntax?.FirstAncestorOrSelf<RecordDeclarationSyntax>();
                if (record is not null
                    && Compilation.GetSemanticModel(tree).GetDeclaredSymbol(record, cancellationToken)
                        is INamedTypeSymbol owner)
                {
                    var name = owner.GetStepIdentity().DisplayName.Replace("@", "", StringComparison.Ordinal);
                    if (step.PrivateOwnerArity is not null)
                    {
                        if (syntax!.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method
                            || method.Parent != record)
                        {
                            continue;
                        }
                        name += "." + method.Identifier.ValueText;
                    }
                    if (name == composition)
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }

    private SyntaxTree Parse(string source, string path)
        => CSharpSyntaxTree.ParseText(
            source, _parseOptions, path, cancellationToken: TestContext.Current.CancellationToken);

    private static MetadataReference[] CreateReferences()
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return new[]
        {
            typeof(object), typeof(ImmutableArray), typeof(IStep<>), typeof(Console), typeof(IServiceProvider)
        }
            .Select(static t => t.Assembly.Location)
            .Concat(new[]
            {
                "System.Runtime", "System.Collections", "System.Linq", "System.Threading", "System.Threading.Tasks"
            }.Select(name => Path.Combine(runtime, name + ".dll")))
            .Distinct()
            .Select(static path => MetadataReference.CreateFromFile(path))
            .ToArray();
    }

    // The generated code of Hot Chocolate also needs the framework and the extension libraries. The other assemblies of
    // this project, such as the examples, could declare the types of a test a second time.
    private static MetadataReference[] CreateHotChocolateReferences()
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        string[] libraries = ["HotChocolate", "GreenDonut", "Microsoft.Extensions."];
        var known = s_references.Select(static reference => reference.Display).ToHashSet();
        return [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => !known.Contains(path)
                && (Path.GetDirectoryName(path) == runtime
                    || libraries.Any(name => Path.GetFileName(path).StartsWith(name, StringComparison.Ordinal))))
            .Select(static path => MetadataReference.CreateFromFile(path))];
    }

    private static MetadataReference[] CreateAspNetCoreReferences()
    {
        // This fixture is linked into other test projects that do not reference ASP.NET Core.
        var trusted = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var routing = trusted.First(path => Path.GetFileName(path) == "Microsoft.AspNetCore.Routing.dll");
        var sharedFramework = Path.GetDirectoryName(routing);
        var known = s_references.Select(static reference => reference.Display).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. trusted
                .Where(path =>
                    !known.Contains(path)
                    && (
                        Path.GetDirectoryName(path) == runtime
                        || Path.GetDirectoryName(path) == sharedFramework
                        || Path.GetFileName(path) == "Foam.AspNetCore.dll")
                )
                .Select(static path => MetadataReference.CreateFromFile(path))
        ];
    }

    public static AnalyzerOptions WithBuildProperty(string property, string? value)
        => new([], new BuildPropertyOptions(property, value));

    private sealed class BuildPropertyOptions(string property, string? value) : AnalyzerConfigOptionsProvider
    {
        private static readonly AnalyzerConfigOptions s_empty = new Values("", null);

        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values($"build_property.{property}", value);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => s_empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => s_empty;

        private sealed class Values(string name, string? setting) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
            {
                value = key == name ? setting : null;
                return value is not null;
            }
        }
    }
}

internal sealed record RunResult(
    CSharpCompilation Input,
    CSharpCompilation Output,
    GeneratorRunResult Result,
    ImmutableArray<Diagnostic> GeneratorDiagnostics)
{
    public string GetSource(string name)
        => Result.GeneratedSources.Single(g => g.HintName == name + ".g.cs").SourceText.ToString();

    public Task<Diagnostic[]> AnalyzeAsync() => AnalyzeAsync(options: null);

    public async Task<Diagnostic[]> AnalyzeAsync(AnalyzerOptions? options)
    {
        var diagnostics = await Output
            .WithAnalyzers(FoamAnalyzerSet.All, options)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return GeneratorDiagnostics.Concat(diagnostics)
            .OrderBy(d => d.Location.SourceSpan.Start)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .ToArray();
    }

    public void AssertValid()
    {
        Assert.Empty(GeneratorDiagnostics);
        Assert.Empty(Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    public MetadataReference EmitReference(bool metadataOnly = false)
    {
        using var stream = new MemoryStream();
        var options = new Microsoft.CodeAnalysis.Emit.EmitOptions(metadataOnly: metadataOnly);
        var result = Output.Emit(stream, options: options, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    public int Count(string name, IncrementalStepRunReason reason)
        => Result.TrackedSteps[name].SelectMany(static s => s.Outputs).Count(o => o.Reason == reason);
}
