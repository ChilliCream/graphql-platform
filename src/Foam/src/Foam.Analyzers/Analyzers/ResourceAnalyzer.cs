using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks that automatically managed resources have a disposal contract.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ResourceAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [Errors.MissingResourceCleanup];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = KnownTypeSymbols.GetOrCreate(start.Compilation);
            if (symbols.StepMarker is { } marker)
            {
                start.RegisterSyntaxNodeAction(
                    context => AnalyzeMethod(context, symbols, marker),
                    SyntaxKind.MethodDeclaration);
            }
        });
    }

    private static void AnalyzeMethod(
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker)
    {
        if ((StepExecution.FindMethod(context, marker) ?? StepExecution.FindPrivateComposition(context, symbols))
                is not { } method
            || !StepExecution.IsComposition(context, method, symbols))
        {
            return;
        }

        var syntax = (MethodDeclarationSyntax)context.Node;
        CompositionFactoryCheck? factories = null;
        foreach (var call in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var args = call.ArgumentList.Arguments;
            if (args.Count != 2
                || SymbolExtensions.NameOf(call.Expression) != "Using"
                || context.SemanticModel.GetSymbolInfo(call, context.CancellationToken).Symbol
                    is not IMethodSymbol target
                || target.Name != "Using"
                || !target.ContainingType.IsDefinition(symbols.Flow)
                || !CompositionOperations.IsFramework(target, marker)
                || CompositionOperations.IsFactory(target, symbols))
            {
                continue;
            }

            factories ??= new(context.SemanticModel, syntax, method.ContainingType, symbols, context.CancellationToken);
            if (!factories.HasMismatch(call))
            {
                CheckDisposal(
                    context,
                    SymbolExtensions.ArgumentFor(args, 0, "acquire"),
                    target.TypeArguments[0],
                    method.ContainingType,
                    symbols);
            }
        }
    }

    // The acquisition step may come from a generated factory. Check its inferred
    // resource type once the compiler has bound the complete invocation.
    private static void CheckDisposal(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax acquire,
        ITypeSymbol resource,
        INamedTypeSymbol step,
        KnownTypeSymbols symbols)
    {
        if (resource is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            resource = nullable.TypeArguments[0];
        }

        var asyncDisposable = symbols.AsyncDisposable;
        if (resource.TypeKind != TypeKind.Error
            && !CanDispose(resource)
            && !resource.AllInterfaces.Any(CanDispose))
        {
            var descriptor = Errors.MissingResourceCleanup;
            var location = acquire.GetLocation();
            var type = resource.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(descriptor, location)
                    .What(string.Format(ResourceAnalyzer_CheckDisposal_What, step.Name, acquire))
                    .Found(string.Format(ResourceAnalyzer_CheckDisposal_Found, type))
                    .Guide(string.Format(ResourceAnalyzer_CheckDisposal_Guide, type))
                    .Step(step.GetStepIdentity().DisplayName)
                    .BuildDiagnostic());
        }

        bool CanDispose(ITypeSymbol type)
            => type.SpecialType == SpecialType.System_IDisposable
            || SymbolEqualityComparer.Default.Equals(type, asyncDisposable);
    }
}
