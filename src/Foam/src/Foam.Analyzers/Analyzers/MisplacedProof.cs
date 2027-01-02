using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Finds <c>Proves</c> outside a step where Foam follows no answer. The generator checks the attributes of steps.
/// </summary>
internal static class MisplacedProof
{
    public static void Analyze(SyntaxNodeAnalysisContext context, KnownTypeSymbols symbols)
    {
        // The syntax rules out almost every attribute before it is bound.
        var attribute = (AttributeSyntax)context.Node;
        if (attribute.Parent is not AttributeListSyntax { Parent: { } owner } list
            || owner is not (ParameterSyntax or MethodDeclarationSyntax)
                && !IsOnAccessorValue(owner, list)
                && list.Target?.Identifier.IsKind(SyntaxKind.ReturnKeyword) != true
            || context.SemanticModel.GetSymbolInfo(attribute, context.CancellationToken).Symbol?.ContainingType
                is not { } type)
        {
            return;
        }
        var proves = type.IsDefinition(symbols.ProvesAttribute) || type.IsDefinition(symbols.ProvesNameAttribute);
        var condition =
            proves ? "Proves"
            : type.IsDefinition(symbols.RequiresAttribute) || type.IsDefinition(symbols.RequiresNameAttribute)
                ? "Requires"
            : type.IsDefinition(symbols.EnsuresAttribute) ? "Ensures" : null;
        if (condition is null)
        {
            return;
        }

        // C# declares no symbol for a lambda.
        var target =
            owner is LambdaExpressionSyntax
                ? context.SemanticModel.GetSymbolInfo(owner, context.CancellationToken).Symbol
                : context.SemanticModel.GetDeclaredSymbol(owner, context.CancellationToken);
        if (target is IMethodSymbol accessor && IsOnAccessorValue(owner, list))
        {
            target = accessor.Parameters.Last();
        }
        var declaring = target is IParameterSymbol ? target.ContainingSymbol : target;
        if (declaring is IMethodSymbol method
            && method.ContainingType is { } ownerType
            && PrivateCompositions.IsCandidate(method, ownerType, symbols)
            && ownerType.HasAttribute(symbols.StepAttribute)
            && ownerType
                .GetMembers("Execute")
                .OfType<IMethodSymbol>()
                .Any(execute => execute.ReturnType.IsDefinition(symbols.Step)))
        {
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.WrongConditionAttribute, attribute.GetLocation())
                    .What(string.Format(MisplacedProof_Analyze_PrivateComposition, condition, method.Name))
                    .BuildDiagnostic());
            return;
        }
        if (list.Target?.Identifier.IsKind(SyntaxKind.ReturnKeyword) == true
            && type.IsDefinition(symbols.RequiresAttribute))
        {
            if (owner is not MethodDeclarationSyntax
                || declaring is not IMethodSymbol { Name: "Execute", ContainingType.IsRecord: true } execute
                || !execute.ContainingType.HasAttribute(symbols.StepAttribute))
            {
                var name = owner is LambdaExpressionSyntax ? "lambda" : declaring?.Name;
                var fact = type.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                context.ReportDiagnostic(
                    FoamDiagnosticBuilder
                        .Create(Errors.WrongConditionAttribute, attribute.GetLocation())
                        .What(string.Format(MisplacedProof_Analyze_ReturnRequires, name, fact))
                        .BuildDiagnostic());
            }
            return;
        }
        if (!proves
            || declaring is null
            || IsPartOfStep(declaring, symbols)
            || owner is MethodDeclarationSyntax && list.Target?.Identifier.IsKind(SyntaxKind.ReturnKeyword) != true)
        {
            return;
        }

        if (target is IParameterSymbol resultInput
            && declaring is IMethodSymbol resultMethod
            && PrivateResultMethods.IsCandidate(resultMethod, resultMethod.ContainingType, symbols)
            && resultMethod.ContainingType.HasAttribute(symbols.StepAttribute)
            && resultMethod.ContainingType.GetMembers("Execute").OfType<IMethodSymbol>()
                .Any(method => method.ReturnType.IsDefinition(symbols.Step)))
        {
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.WrongConditionAttribute, attribute.GetLocation())
                    .What(string.Format(MisplacedProof_Analyze_ResultWhat, resultMethod.Name, resultInput.Name))
                    .Guide(MisplacedProof_Analyze_ResultGuide)
                    .BuildDiagnostic());
            return;
        }

        var problem = target is IParameterSymbol input
            ? DescribeInput(input, declaring)
            : DescribeNonStepProof(declaring);
        if (problem is not null)
        {
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.ProofWithoutAnswer, attribute.GetLocation())
                    .What(problem)
                    .Guide(MisplacedProof_Analyze_Guide)
                    .BuildDiagnostic());
        }
    }

    // The value of an accessor has no declaration of its own. A 'get' has none, and C# ignores the attribute there.
    private static bool IsOnAccessorValue(SyntaxNode owner, AttributeListSyntax list)
        => owner is AccessorDeclarationSyntax
        && !owner.IsKind(SyntaxKind.GetAccessorDeclaration)
        && list.Target?.Identifier.IsKind(SyntaxKind.ParamKeyword) == true;

    private static string? DescribeInput(IParameterSymbol input, ISymbol declaring)
    {
        var block = declaring as INamedTypeSymbol;
        var method = declaring as IMethodSymbol;
        if (block is null && method?.MethodKind != MethodKind.Ordinary)
        {
            return string.Format(MisplacedProof_DescribeInput_WhatIgnoredProof, input.Name);
        }

        // The receiver of an extension block with static members alone needs no name.
        var name = input.Name.Length == 0 ? "its receiver" : $"'{input.Name}'";
        var declaration =
            $"{(block is null ? $"'{declaring.Name}'" : "The extension block")} declares 'Proves' on {name}";
        if (input.RefKind is RefKind.Ref or RefKind.Out)
        {
            return $"{declaration}, but the method can replace that value.";
        }
        if (input.IsParams)
        {
            return $"{declaration}, but Foam does not follow a 'params' input.";
        }
        if (block is not null)
        {
            // The accessors of a property are members too.
            var other = block
                .GetMembers()
                .FirstOrDefault(static member =>
                    member is not IMethodSymbol { AssociatedSymbol: not null }
                    && (member is not IMethodSymbol item || item.IsStatic || !AnswerProofInspector.IsAnswer(item))
                );
            return other switch
            {
                null => null,
                IMethodSymbol { IsStatic: true, MethodKind: MethodKind.Ordinary } =>
                    $"{declaration}, but '{other.Name}' is static and does not take that value.",
                _ => $"{declaration}, but '{other.Name}' is no method that returns 'bool'."
            };
        }
        return AnswerProofInspector.IsAnswer(method!)
            ? null
            : $"{declaration}, but it returns '{DescribeReturn(method!)}', not 'bool'.";
    }

    private static string DescribeReturn(IMethodSymbol method)
    {
        var type = method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        return method.ReturnsByRef ? "ref " + type
            : method.ReturnsByRefReadonly ? "ref readonly " + type : type;
    }

    // An accessor has the name of its property, and a lambda has none.
    private static string DescribeNonStepProof(ISymbol declaring)
        => declaring switch
        {
            IMethodSymbol { AssociatedSymbol: { } member } => string.Format(
                MisplacedProof_DescribeNonStepProof_WhatNamed,
                member.Name),
            { Name.Length: 0 } => MisplacedProof_DescribeNonStepProof_WhatLambda,
            _ => string.Format(MisplacedProof_DescribeNonStepProof_WhatNamed, declaring.Name)
        };

    // A factory repeats the attributes of its step.
    private static bool IsPartOfStep(ISymbol declaring, KnownTypeSymbols symbols)
        => declaring is IMethodSymbol { ContainingType: { } type } method
        && (
            method.HasAttribute(symbols.StepFactoryAttribute)
            || (method.MethodKind == MethodKind.Constructor || method.Name == "Execute")
                && (type.HasAttribute(symbols.StepAttribute) || type.HasAttribute(symbols.StepContractAttribute)));
}
