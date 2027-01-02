using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using Foam.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Testing.Compilation;

/// <summary>
/// Holds the Foam diagnostics reported when compiling C# sources in a test.
/// </summary>
public sealed class FoamCompilation
{
    private static readonly CSharpParseOptions s_parseOptions = new(LanguageVersion.CSharp15);
    private static readonly Lazy<ImmutableArray<MetadataReference>> s_references = new(CreateReferences);
    private static readonly Lazy<ImmutableArray<DiagnosticAnalyzer>> s_analyzers = new(CreateAnalyzers);

    private FoamCompilation(ImmutableArray<Diagnostic> diagnostics)
    {
        Diagnostics = diagnostics;
    }

    /// <summary>
    /// Gets the diagnostics reported by the Foam generator and analyzers.
    /// </summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    /// <summary>
    /// Asserts that the compilation did not report any Foam diagnostics.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The compilation reported Foam diagnostics. The exception includes every diagnostic's full message.
    /// </exception>
    public void ShouldHaveNoFoamDiagnostics()
    {
        if (!Diagnostics.IsEmpty)
        {
            throw ThrowHelper.UnexpectedFoamDiagnostics(Diagnostics);
        }
    }

    /// <summary>
    /// Compiles the sources as one library with nullable reference types enabled and runs the Foam compiler checks.
    /// </summary>
    /// <param name="sources">
    /// The complete C# source texts, one per file, with their own using directives.
    /// </param>
    /// <returns>
    /// The result containing the Foam diagnostics, ordered by file path and position.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The generator or an analyzer failed to run, or C# errors occurred without any Foam diagnostics.
    /// </exception>
    public static FoamCompilation Verify(params string[] sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var trees = sources.Select(
            static (source, index) => CSharpSyntaxTree.ParseText(source, s_parseOptions, $"Source{index + 1}.cs"));
        var compilation = CSharpCompilation.Create(
            "FoamCompilation",
            trees,
            s_references.Value,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver
            .Create([new FoamGenerator().AsSourceGenerator()], parseOptions: s_parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatedDiagnostics);
        if (driver.GetRunResult().Results.Single().Exception is { } exception)
        {
            throw ThrowHelper.GeneratorFailed(exception);
        }

        var analyzedDiagnostics = output
            .WithAnalyzers(s_analyzers.Value)
            .GetAllDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();
        var analyzerFailures = analyzedDiagnostics.Where(static diagnostic => diagnostic.Id is "AD0001" or "AD0002");
        if (analyzerFailures.Any())
        {
            throw ThrowHelper.AnalyzersFailed(analyzerFailures);
        }

        var diagnostics = generatedDiagnostics
            .Concat(analyzedDiagnostics)
            .Where(static diagnostic => diagnostic.Id.StartsWith("FOAM", StringComparison.Ordinal))
            .OrderBy(static diagnostic => diagnostic.Location.GetLineSpan().Path, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Location.SourceSpan.Start)
            .ThenBy(static diagnostic => diagnostic.Id, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparer.Ordinal)
            .ToImmutableArray();
        if (diagnostics.IsEmpty)
        {
            var errors = analyzedDiagnostics.Where(static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error
            );
            if (errors.Any())
            {
                throw ThrowHelper.CompilationFailed(errors);
            }
        }

        return new FoamCompilation(diagnostics);
    }

    private static ImmutableArray<MetadataReference> CreateReferences()
        => ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(typeof(StepAttribute).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToImmutableArray();

    private static ImmutableArray<DiagnosticAnalyzer> CreateAnalyzers()
    {
        var analyzers = typeof(FoamGenerator)
            .Assembly.GetTypes()
            .Where(static type =>
                !type.IsAbstract
                && typeof(DiagnosticAnalyzer).IsAssignableFrom(type)
                && type.GetCustomAttribute<DiagnosticAnalyzerAttribute>() is { } attribute
                && attribute.Languages.Contains(LanguageNames.CSharp)
            )
            .Select(static type => (DiagnosticAnalyzer)Activator.CreateInstance(type, nonPublic: true)!)
            .ToImmutableArray();

        return analyzers.IsEmpty ? throw ThrowHelper.NoAnalyzers() : analyzers;
    }
}
