using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Finds a project with steps whose language version cannot compile the generated code.
/// </summary>
internal static class LanguageVersionInspector
{
    // The generated result types are unions. The Roslyn version that this project references has no name for C# 15.
    private const LanguageVersion CSharp15 = (LanguageVersion)1500;

    public static bool IsSupported(CSharpCompilation compilation) => compilation.LanguageVersion >= CSharp15;

    /// <summary>
    /// Returns one error for the project, at its first step, or null if the version is supported or there is no step.
    /// </summary>
    public static UnsupportedLanguageVersionInfo? Inspect(
        CSharpCompilation compilation,
        CancellationToken cancellationToken)
    {
        if (IsSupported(compilation))
        {
            return null;
        }

        Location? first = null;
        var factories = new HashSet<(string Namespace, string Name)>();
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        foreach (var tree in compilation.SyntaxTrees)
        {
            foreach (var syntax in DeclarationInspector.FindCandidates(tree.GetRoot(cancellationToken)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (compilation.GetSemanticModel(tree).GetDeclaredSymbol(syntax, cancellationToken) is { } type
                    && type.GetAttributes().Any(attribute => symbols.IsStep(attribute.AttributeClass)))
                {
                    first ??= syntax.Identifier.GetLocation();
                    if (type.GetStepGroup() is { } group)
                    {
                        AddFactory(type, group.FactoryClass);
                        if (StepConstructorInspector.FindSourceConstructor(type, cancellationToken)
                                is { Parameters.Length: > 0 } constructor
                            && constructor.Parameters[0].Type.IsDefinition(symbols.Step))
                        {
                            AddFactory(type, group.ChainClass);
                        }
                    }
                    else
                    {
                        factories.Add((type.NamespaceName(), "Steps"));
                    }
                }
            }
        }

        return first is null
            ? null
            : new(
                FoamDiagnosticBuilder
                    .Create(Errors.UnsupportedLanguageVersion, first)
                    .What(
                        string.Format(
                            LanguageVersionInspector_Inspect_What,
                            compilation.LanguageVersion.ToDisplayString()))
                    .Found(LanguageVersionInspector_Inspect_Found)
                    .Guide(LanguageVersionInspector_Inspect_Guide)
                    .Build(),
                new(
                    factories
                        .OrderBy(static factory => factory.Namespace, StringComparer.Ordinal)
                        .ThenBy(static factory => factory.Name, StringComparer.Ordinal)));

        void AddFactory(INamedTypeSymbol step, string name)
        {
            if (step.ContainingNamespace.GetTypeMembers(name, 0).IsEmpty)
            {
                factories.Add((step.NamespaceName(), name));
            }
        }
    }
}
