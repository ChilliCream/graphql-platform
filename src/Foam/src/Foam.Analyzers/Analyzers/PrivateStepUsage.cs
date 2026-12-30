using Foam.Analyzers.Analysis;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

internal static class PrivateStepUsage
{
    public static void AnalyzeFlowCall(SyntaxNodeAnalysisContext context, KnownTypeSymbols symbols)
    {
        var call = (InvocationExpressionSyntax)context.Node;
        if (SymbolExtensions.NameOf(call.Expression) != "Step"
            || GeneratedTree.IsFromFoam(call.SyntaxTree, "Foam.", context.CancellationToken))
        {
            return;
        }

        var syntax = call.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (syntax is not null
            && FailingPattern.Find(context.SemanticModel, syntax, context.CancellationToken) is not null)
        {
            return;
        }
        var model = context.SemanticModel;
        var selected = model.GetSymbolInfo(call, context.CancellationToken).Symbol;
        var isFlowStep = selected is not null
            ? PrivateStepSyntax.IsFlowStep(selected, symbols)
            : PrivateStepSyntax.IsFlowStepGroup(
                model.GetMemberGroup(call.Expression, context.CancellationToken),
                symbols);
        if (!isFlowStep)
        {
            return;
        }
        var method = syntax is null ? null : model.GetDeclaredSymbol(syntax, context.CancellationToken);
        var issue = PrivateStepDeclaration.ReadMisuse(
            call,
            syntax,
            method,
            PrivateStepDeclaration.IsComposition(method?.ContainingType, symbols),
            symbols);
        if (issue is null
            && method is not null
            && syntax is not null
            && PrivateStepSyntax.ReadLambda(method, method.ContainingType, model, symbols, context.CancellationToken)
                is { FailingPattern: null, Lambda: var lambda })
        {
            issue = DeclarationInspector.ReadPrivateReturn(
                method,
                syntax,
                lambda,
                model,
                symbols,
                context.CancellationToken);
        }
        if (issue?.BuildDiagnostic() is { } diagnostic
            && !ReportedByGenerator(context, diagnostic))
        {
            context.ReportDiagnostic(diagnostic);
        }
    }

    private static bool ReportedByGenerator(SyntaxNodeAnalysisContext context, Diagnostic diagnostic)
    {
        var token = context.CancellationToken;
        var marker = RejectedPlanFileBuilder.DiagnosticMarker(
            diagnostic.Id,
            diagnostic.Location.SourceTree!.FilePath,
            diagnostic.Location.SourceSpan.Start);
        return context.Compilation.SyntaxTrees.Any(tree =>
            GeneratedTree.IsFromFoam(tree, "Foam.RejectedPlan.", token)
            && tree.GetText(token).Lines.Any(line => line.ToString() == marker)
        );
    }

    public static void AnalyzeReference(SyntaxNodeAnalysisContext context, KnownTypeSymbols symbols)
    {
        var name = (SimpleNameSyntax)context.Node;
        var owner = context.ContainingSymbol?.ContainingType;
        for (; owner is not null; owner = owner.ContainingType)
        {
            if (owner
                    .GetMembers(name.Identifier.ValueText)
                    .Any(member =>
                        member is IMethodSymbol method
                        && method.DeclaredAccessibility == Accessibility.Private
                        && method.ReturnType.IsDefinition(symbols.Step)
                        && method.Locations.Any(static site => site.IsInSource)
                    ) && PrivateStepDeclaration.IsComposition(owner, symbols))
            {
                break;
            }
        }
        if (owner is null)
        {
            return;
        }

        var site =
            name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? (ExpressionSyntax)access : name;
        if (site.Parent is InvocationExpressionSyntax invocation
            && invocation.Expression == site)
        {
            site = invocation;
        }
        var enclosing = site.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (enclosing is not null
            && FailingPattern.Find(context.SemanticModel, enclosing, context.CancellationToken) is not null)
        {
            return;
        }
        // A cref or nameof only names the method. The compiler reports calls that do not bind.
        var model = context.SemanticModel;
        var token = context.CancellationToken;
        if (site.IsPartOfStructuredTrivia()
            || GeneratedTree.IsFromFoam(site.SyntaxTree, "Foam.", token)
            || site.Ancestors()
                .OfType<InvocationExpressionSyntax>()
                .Any(call =>
                    model.GetSymbolInfo(call, token) is { Symbol: null, CandidateReason: not CandidateReason.LateBound }
                ))
        {
            return;
        }
        var info = model.GetSymbolInfo(site, token);
        if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is not IMethodSymbol target
            || PrivateStepSyntax.ReadLambda(target, owner, context.SemanticModel, symbols, context.CancellationToken)
                is null)
        {
            return;
        }

        var inExecute =
            enclosing?.Identifier.ValueText == "Execute"
            && context.SemanticModel.GetDeclaredSymbol(enclosing, context.CancellationToken) is { } method
            && method.ReturnType.IsDefinition(symbols.Step)
            && SymbolEqualityComparer.Default.Equals(owner, method.ContainingType);
        if (inExecute
            && (
                new PlanPositionCheck(context.SemanticModel, enclosing!, symbols, context.CancellationToken).Contains(
                    site)
                || site is InvocationExpressionSyntax && HasProjectionCheck(site, context, symbols)))
        {
            return;
        }
        var issue = inExecute
            ? PrivateStepDeclaration.PassedAsValue(site, target)
            : PrivateStepDeclaration.OutsideExecute(site, target);
        context.ReportDiagnostic(issue.BuildDiagnostic());
    }

    public static void AnalyzeRequires(SyntaxNodeAnalysisContext context, KnownTypeSymbols symbols)
    {
        var attribute = (AttributeSyntax)context.Node;
        var declaration = attribute.Parent?.Parent;
        var onLambdaParameter = declaration is ParameterSyntax { Parent.Parent: AnonymousFunctionExpressionSyntax };
        if (onLambdaParameter)
        {
            declaration = declaration!.Parent!.Parent;
        }
        if (declaration
                is not (
                    MethodDeclarationSyntax
                    or LocalFunctionStatementSyntax
                    or AccessorDeclarationSyntax
                    or AnonymousFunctionExpressionSyntax)
            || context
                .SemanticModel.GetSymbolInfo(attribute, context.CancellationToken)
                .Symbol?.ContainingType.IsDefinition(symbols.RequiresAttribute) != true)
        {
            return;
        }
        if (declaration is AnonymousFunctionExpressionSyntax)
        {
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.WrongConditionAttribute, attribute.GetLocation())
                    .What(
                        onLambdaParameter
                            ? PrivateStepUsage_RequiresOnLambdaParameter
                            : PrivateStepUsage_RequiresOnLambda)
                    .BuildDiagnostic());
            return;
        }
        if (context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken) is not IMethodSymbol method
            || PrivateStepDeclaration.IsComposition(method.ContainingType, symbols)
                && PrivateStepSyntax.ReadLambda(
                    method,
                    method.ContainingType,
                    context.SemanticModel,
                    symbols,
                    context.CancellationToken)
                    is not null)
        {
            return;
        }
        var name = method.ContainingType.GetStepIdentity().DisplayName + "." + method.Name;
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.WrongConditionAttribute, attribute.GetLocation())
                .Step(name)
                .What(string.Format(PrivateStepUsage_RequiresOnOtherMethod, name))
                .BuildDiagnostic());
    }

    private static bool HasProjectionCheck(
        ExpressionSyntax site,
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols)
    {
        SyntaxNode expression = site;
        while (
            expression.Parent
                is ParenthesizedExpressionSyntax
                    or CastExpressionSyntax
                    or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression }
            || expression.Parent is ConditionalExpressionSyntax conditional && expression != conditional.Condition
            || expression.Parent is SwitchExpressionArmSyntax arm && expression == arm.Expression
            || expression is SwitchExpressionArmSyntax && expression.Parent is SwitchExpressionSyntax
        )
        {
            expression = expression.Parent;
        }
        if (expression.Parent is LetClauseSyntax)
        {
            return true;
        }
        var node = expression.Parent switch
        {
            LambdaExpressionSyntax lambda => lambda,
            ReturnStatementSyntax { Parent: BlockSyntax { Parent: LambdaExpressionSyntax lambda } } => lambda,
            _ => null
        };
        return node?.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
            && SymbolExtensions.NameOf(call.Expression) == "Map"
            && context.SemanticModel.GetSymbolInfo(call, context.CancellationToken).Symbol is IMethodSymbol method
            && method.ContainingType.IsDefinition(symbols.StepExtensions);
    }
}
