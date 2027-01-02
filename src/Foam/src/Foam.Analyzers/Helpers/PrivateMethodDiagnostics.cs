using Foam.Analyzers.Analysis;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Helpers;

internal static class PrivateMethodDiagnostics
{
    public const string DeclarationRejection = "private method declaration";
    public const string NullOperatorRejection = "null operator on a plan call";

    public static bool IsPrivateStepMethod(IMethodSymbol method, INamedTypeSymbol owner, KnownTypeSymbols symbols)
        => method
            is { DeclaredAccessibility: Accessibility.Private, MethodKind: MethodKind.Ordinary, Name: not "Execute" }
        && method.ReturnType.IsDefinition(symbols.Step)
        && SymbolEqualityComparer.Default.Equals(method.ContainingType, owner);

    public static bool HasOverloads(IMethodSymbol method)
        => method.ContainingType.GetMembers(method.Name).Count(static member => !member.IsImplicitlyDeclared) > 1;

    public static DiagnosticInfo? Declaration(IMethodSymbol method, INamedTypeSymbol owner, KnownTypeSymbols symbols)
    {
        if (!IsPrivateStepMethod(method, owner, symbols))
        {
            return null;
        }

        var step = owner.GetStepIdentity().DisplayName;
        var name = method.Name;
        var declaration = method.OriginalDefinition.PartialDefinitionPart ?? method.OriginalDefinition;
        foreach (var parameter in declaration.TypeParameters)
        {
            if ((
                    parameter.Name == owner.Name
                    || parameter.Name == "Plan"
                    || parameter.Name.StartsWith("__Foam", StringComparison.Ordinal)
                    || owner.TypeParameters.Any(item => item.Name == parameter.Name))
                && parameter.Locations.FirstOrDefault(static location => location.IsInSource) is { } location)
            {
                return Build(
                    location,
                    step,
                    string.Format(PrivateMethodDiagnostics_TypeParameterName, step, name, parameter.Name));
            }
        }

        string? message = null;
        if (declaration.IsPartialDefinition)
        {
            message = string.Format(PrivateMethodDiagnostics_Partial, step, name);
        }
        else if (declaration.RefKind != RefKind.None)
        {
            message = string.Format(PrivateMethodDiagnostics_RefReturn, step, name);
        }
        else if (name == "RunAsync")
        {
            message = string.Format(PrivateMethodDiagnostics_ReservedName, step, name);
        }
        else if (HasOverloads(method))
        {
            declaration = owner
                .GetMembers(name)
                .OfType<IMethodSymbol>()
                .First(item =>
                    item.DeclaredAccessibility == Accessibility.Private && item.ReturnType.IsDefinition(symbols.Step)
                );
            message = string.Format(PrivateMethodDiagnostics_Overload, step, name);
        }
        else
        {
            foreach (var input in declaration.Parameters)
            {
                if (input.RefKind != RefKind.None)
                {
                    message = string.Format(PrivateMethodDiagnostics_ByReference, step, name, input.Name);
                    break;
                }
                if (input.IsParams)
                {
                    message = string.Format(PrivateMethodDiagnostics_Params, step, name, input.Name);
                    break;
                }
                if (IsStepInput(input, symbols))
                {
                    message = string.Format(PrivateMethodDiagnostics_StepInput, step, name, input.Name);
                    break;
                }
            }
        }
        return
            message is not null
            && declaration.Locations.FirstOrDefault(static location => location.IsInSource) is { } site
            ? FoamDiagnosticBuilder
                .Create(Errors.PrivateMethodUsage, site)
                .Step(step)
                .What(message)
                .PlanRejection(DeclarationRejection, step)
                .Build() with
            {
                PrivateBodySite = true
            }
            : null;
    }

    public static FoamDiagnosticBuilder? ResultTraversal(LeafOutcomes.OutcomeSite site)
    {
        if (site.UnboundResultCall is null
            && site.RecursiveConstruction is null
            && !site.TraversalLimit)
        {
            return null;
        }
        var owner = site.Model.GetDeclaredSymbol(site.Declaration)?.ContainingType;
        var step = owner?.GetStepIdentity().DisplayName ?? "";
        var message =
            site.UnboundResultCall is { } unresolved ? UnboundMessage(step, unresolved)
            : site.RecursiveConstruction is { } recursive
                ? string.Format(PrivateMethodDiagnostics_ResultCycle, step, recursive.Name)
            : PrivateMethodDiagnostics_ResultLimit;
        return FoamDiagnosticBuilder
            .Create(Errors.PrivateMethodUsage, site.Expression.GetLocation())
            .Step(step)
            .What(message);
    }

    public static bool RejectsPlan(DiagnosticInfo issue)
        => issue.DescriptorId == Errors.PrivateMethodUsage.Id
        || issue.Properties.Rejects(NullOperatorRejection)
        || issue.Properties.Rejects(PrivateResultMethods.MethodGroupRejection)
        || issue.Properties.Rejects(PrivateCompositionNames.TypeArgumentRejection);

    public static bool IsStepInput(IParameterSymbol input, KnownTypeSymbols symbols)
        => input.Type.IsDefinition(symbols.Step)
        || input.Type.AllInterfaces.Any(type => type.IsDefinition(symbols.Step))
        || input.Type.HasAttribute(symbols.StepAttribute);

    public static bool HasOtherReceiver(ExpressionSyntax expression, IMethodSymbol method)
        => !method.IsStatic
        && (expression is InvocationExpressionSyntax call ? call.Expression : expression)
            is MemberAccessExpressionSyntax { Expression: var receiver }
        && SymbolExtensions.Unwrap(receiver) is not ThisExpressionSyntax;

    public static DiagnosticInfo OtherReceiver(ExpressionSyntax expression, IMethodSymbol method)
    {
        var step = method.ContainingType.GetStepIdentity().DisplayName;
        return Build(
            expression.GetLocation(),
            step,
            string.Format(PrivateMethodDiagnostics_OtherReceiver, step, method.Name));
    }

    public static DiagnosticInfo MissingTypeArguments(ExpressionSyntax expression, IMethodSymbol method)
    {
        var step = method.ContainingType.GetStepIdentity().DisplayName;
        return Build(
            expression.GetLocation(),
            step,
            string.Format(PrivateMethodDiagnostics_MissingTypeArguments, step, method.Name));
    }

    public static DiagnosticInfo UnboundCall(ExpressionSyntax expression, IMethodSymbol method)
    {
        var step = method.ContainingType.GetStepIdentity().DisplayName;
        return Build(expression.GetLocation(), step, UnboundMessage(step, method));
    }

    private static string UnboundMessage(string step, IMethodSymbol method)
        => string.Format(
            method.Arity == 0 ? PrivateMethodDiagnostics_UnboundCall : PrivateMethodDiagnostics_MissingTypeArguments,
            step,
            method.Name);

    public static DiagnosticInfo? ChildUse(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        IMethodSymbol method,
        string child,
        CancellationToken cancellationToken)
    {
        foreach (var name in syntax.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (name.Identifier.ValueText == child
                && IsChild(model.GetSymbolInfo(name, cancellationToken).Symbol, method.ContainingType)
                && !IsNameOf(model, name, cancellationToken))
            {
                var step = method.ContainingType.GetStepIdentity().DisplayName;
                return Build(
                    name.GetLocation(),
                    step,
                    string.Format(PrivateMethodDiagnostics_UsesChild, step, method.Name, child));
            }
        }
        return null;
    }

    private static bool IsChild(ISymbol? symbol, INamedTypeSymbol owner)
        => (
            symbol
            is IPropertySymbol
                or IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } })
        && SymbolEqualityComparer.Default.Equals(symbol.ContainingType, owner);

    private static bool IsNameOf(SemanticModel model, SyntaxNode name, CancellationToken cancellationToken)
        => name.Ancestors()
            .OfType<InvocationExpressionSyntax>()
            .Any(call =>
                call.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }
                && OperationBinding.Read(model, call, cancellationToken)
                    is Microsoft.CodeAnalysis.Operations.INameOfOperation
            );

    private static DiagnosticInfo Build(Location location, string step, string message)
        => FoamDiagnosticBuilder.Create(Errors.PrivateMethodUsage, location).Step(step).What(message).Build() with
        {
            PrivateBodySite = true
        };
}
