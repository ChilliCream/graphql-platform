using System.Collections.Immutable;
using System.Text;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Reports a language version that cannot compile the generated steps. It replaces all output for the steps.
/// </summary>
internal sealed class LanguageVersionGenerator : ISyntaxGenerator<UnsupportedLanguageVersionInfo>
{
    private static readonly ISyntaxGenerator<UnsupportedLanguageVersionInfo> s_generator =
        new LanguageVersionGenerator();

    /// <summary>
    /// Registers the error and returns whether the project gets it.
    /// </summary>
    public static IncrementalValueProvider<bool> Register(IncrementalGeneratorInitializationContext context)
    {
        var unsupported = context.CompilationProvider.SelectMany(static (compilation, token) =>
            LanguageVersionInspector.Inspect((CSharpCompilation)compilation, token) is { } found
                ? ImmutableArray.Create(found)
                : []
        );
        context.RegisterSourceOutput(unsupported, s_generator.Generate);
        return unsupported.Collect().Select(static (found, _) => !found.IsEmpty);
    }

    public void Generate(SourceProductionContext context, UnsupportedLanguageVersionInfo model)
    {
        context.ReportDiagnostic(RecordGenerator.ToDiagnostic(model.Issue, resolved: null));
        if (model.Factories.Count > 0)
        {
            using IFileBuilder builder = new EmptyFactoryFileBuilder(model.Factories);
            context.AddSource(
                "Foam.Extensions.g.cs",
                SourceText.From(builder.Build(context.CancellationToken), Encoding.UTF8));
        }
    }
}
