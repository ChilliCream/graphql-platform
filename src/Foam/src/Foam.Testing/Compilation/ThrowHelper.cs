using Microsoft.CodeAnalysis;

namespace Foam.Testing.Compilation;

internal static class ThrowHelper
{
    internal static InvalidOperationException GeneratorFailed(Exception exception)
        => new("The Foam generator failed to run.", exception);

    internal static InvalidOperationException NoAnalyzers() => new("No Foam C# analyzers were found.");

    internal static InvalidOperationException AnalyzersFailed(IEnumerable<Diagnostic> diagnostics)
        => new(WithDiagnostics("The Foam analyzers failed to run.", diagnostics));

    internal static InvalidOperationException CompilationFailed(IEnumerable<Diagnostic> diagnostics)
        => new(WithDiagnostics("The source contains compilation errors.", diagnostics));

    internal static InvalidOperationException UnexpectedFoamDiagnostics(IEnumerable<Diagnostic> diagnostics)
        => new(WithDiagnostics("Expected no Foam diagnostics, but found:", diagnostics));

    private static string WithDiagnostics(string heading, IEnumerable<Diagnostic> diagnostics)
        => heading + Environment.NewLine + string.Join(Environment.NewLine, diagnostics.Select(Format));

    // Location is null, against its annotation, for some errors that Roslyn finds in broken code. ToString throws then.
    private static string Format(Diagnostic diagnostic)
        => diagnostic.Location is null
            ? $"{diagnostic.Severity.ToString().ToLowerInvariant()} {diagnostic.Id}: {diagnostic.GetMessage()}"
            : diagnostic.ToString();
}
