using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Finds the simple name Error in a step that C# binds to the generated type although the user has an Error in scope.
/// </summary>
internal static class HiddenErrorType
{
    private const string ErrorName = "Error";

    public static void Analyze(SyntaxNodeAnalysisContext context, KnownTypeSymbols symbols, INamedTypeSymbol marker)
    {
        // A plan that Foam generates repeats the lambdas of the step.
        if (GeneratedTree.IsFromFoam(context.Node.SyntaxTree, "Foam.", context.CancellationToken))
        {
            return;
        }

        var declaration = (RecordDeclarationSyntax)context.Node;
        var model = context.SemanticModel;
        var cancellationToken = context.CancellationToken;
        INamedTypeSymbol? step = null;
        foreach (var name in declaration.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (name.Identifier.ValueText != ErrorName || !IsSimpleTypeName(name))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            step ??= model.GetDeclaredSymbol(declaration, cancellationToken);
            if (step is null
                || !step.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, marker)))
            {
                return;
            }

            if (FindBoundType(model.GetSymbolInfo(name, cancellationToken)) is not { } generated
                || !IsGeneratedError(generated, symbols)
                || FindHidden(model, declaration, generated, symbols) is not { } hidden)
            {
                continue;
            }

            var type = generated.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.ReservedStepMember, name.GetLocation())
                    .Step(step.TypeName())
                    .What(string.Format(HiddenErrorType_Analyze_What, ErrorName, step.Name, type, hidden))
                    .Found(string.Format(HiddenErrorType_Analyze_Found, ErrorName))
                    .FixWithMessage(hidden, string.Format(HiddenErrorType_Analyze_Fix, hidden, type))
                    .BuildDiagnostic());
        }
    }

    // A call such as Error(...) means Flow.Error, and a name after a dot is already qualified.
    private static bool IsSimpleTypeName(IdentifierNameSyntax name)
        => name.Parent switch
        {
            InvocationExpressionSyntax => false,
            MemberAccessExpressionSyntax access => access.Expression == name,
            QualifiedNameSyntax qualified => qualified.Left == name,
            _ => true
        };

    private static INamedTypeSymbol? FindBoundType(SymbolInfo info)
        => info.Symbol is { } symbol
            ? symbol as INamedTypeSymbol
            : info.CandidateReason switch
            {
                CandidateReason.NotAValue => info.CandidateSymbols.FirstOrDefault() as INamedTypeSymbol,
                CandidateReason.NotAnAttributeType => info.CandidateSymbols.FirstOrDefault()?.ContainingType,
                _ => null
            };

    // Foam writes the Error type next to the contract of the step.
    private static bool IsGeneratedError(ISymbol symbol, KnownTypeSymbols symbols)
        => symbol is INamedTypeSymbol { ContainingType: { } owner }
        && owner
            .GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass.IsDefinition(symbols.StepContractAttribute)
                && attribute.ApplicationSyntaxReference is { SyntaxTree: var tree }
                && symbol.DeclaringSyntaxReferences.Any(part => part.SyntaxTree == tree)
            );

    /// <summary>
    /// Writes what the name would mean without the generated type, or returns null if it would mean nothing.
    /// </summary>
    private static string? FindHidden(
        SemanticModel model,
        RecordDeclarationSyntax declaration,
        INamedTypeSymbol generated,
        KnownTypeSymbols symbols)
    {
        var names = GeneratedTypeNames.For(model.Compilation);
        var owner = generated.ContainingType;
        for (var parent = owner.BaseType; parent is not null; parent = parent.BaseType)
        {
            var member = parent
                .GetMembers(ErrorName)
                .FirstOrDefault(member =>
                    member is not IMethodSymbol
                    && !IsGeneratedError(member, symbols)
                    && model.Compilation.IsSymbolAccessibleWithin(member, owner)
                );
            if (member is not null)
            {
                return member is INamedTypeSymbol type ? names.Format(type)
                    : member.IsStatic ? $"{names.Format(parent)}.{ErrorName}" : $"base.{ErrorName}";
            }
        }

        // The attributes before the keyword already see the members of the step.
        return model
            .LookupNamespacesAndTypes(declaration.Keyword.SpanStart, name: ErrorName)
            .Select(static symbol => symbol is IAliasSymbol alias ? alias.Target : symbol)
            .OfType<ITypeSymbol>()
            .Where(static type => type is not INamedTypeSymbol { Arity: not 0 } named || !named.IsDefinition)
            .Select(type => names.Format(type))
            .FirstOrDefault();
    }
}
