using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks that the step a Hot Chocolate resolver returns can be a GraphQL field.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ResolverAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [Errors.ResolverWithoutValue];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = KnownTypeSymbols.GetOrCreate(start.Compilation);
            if (symbols.HotChocolate is { } types)
            {
                start.RegisterSymbolAction(context => AnalyzeMethod(context, symbols, types), SymbolKind.Method);
            }
        });
    }

    private static void AnalyzeMethod(
        SymbolAnalysisContext context,
        KnownTypeSymbols symbols,
        HotChocolateTypeSymbols types)
    {
        // The action also runs for the implementation part of a partial method, which is the same resolver.
        var method = (IMethodSymbol)context.Symbol;
        if (method.PartialDefinitionPart is not null
            || HotChocolateResolverInspector.FindStep(method, symbols) is not { } step
            || !HasNoValue(step, symbols)
            || !HotChocolateResolverInspector.IsResolver(method, types)
            || method.DeclaringSyntaxReferences[0].GetSyntax(context.CancellationToken)
                is not MethodDeclarationSyntax declaration)
        {
            return;
        }

        var name = step.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.ResolverWithoutValue, declaration.ReturnType.GetLocation())
                .Step(step.TypeName())
                .What($"'{method.ContainingType.Name}.{method.Name}' returns '{name}', which has no value.")
                .Found("A GraphQL field needs one.")
                .Guide("Return a value from the step, such as the deleted entity or its id.")
                .BuildDiagnostic());
    }

    // A step whose declaration Foam rejects does not implement the interface, so its value is unknown.
    private static bool HasNoValue(INamedTypeSymbol step, KnownTypeSymbols symbols)
        => step.AllInterfaces.Any(item =>
            item.IsDefinition(symbols.Step) && item.TypeArguments[0].IsDefinition(symbols.Unit)
        );
}
