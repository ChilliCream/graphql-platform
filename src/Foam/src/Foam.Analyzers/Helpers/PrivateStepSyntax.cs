using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

internal static class PrivateStepSyntax
{
    public const int MaxServices = 8;

    public static Body? ReadLambda(
        IMethodSymbol method,
        INamedTypeSymbol owner,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (method.MethodKind != MethodKind.Ordinary
            || method.DeclaredAccessibility != Accessibility.Private
            || method.IsGenericMethod
            || method.ReturnType is not INamedTypeSymbol { TypeArguments.Length: 1 } returned
            || !returned.IsDefinition(symbols.Step)
            || method.Name == "Execute"
            || !SymbolEqualityComparer.Default.Equals(
                method.ContainingType.OriginalDefinition,
                owner.OriginalDefinition)
            || PrivateStepDeclaration.IsReservedOrOverloaded(method)
            || method.IsPartialDefinition
            || method.PartialDefinitionPart is not null
            || method.Parameters.Any(input =>
                input.RefKind != RefKind.None || PrivateStepDeclaration.IsStepInput(input, symbols)
            )
            || method.DeclaringSyntaxReferences.Length != 1
            || method.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is not MethodDeclarationSyntax syntax
            || ReadBody(syntax) is not InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } call
            || SymbolExtensions.NameOf(call.Expression) != "Step"
            || SymbolExtensions.Unwrap(call.ArgumentList.Arguments[0].Expression)
                is not ParenthesizedLambdaExpressionSyntax lambda
            || lambda.ParameterList.Parameters.Count > MaxServices
            || lambda.ParameterList.Parameters.Any(static parameter => parameter.Type is null))
        {
            return null;
        }

        if (syntax.SyntaxTree != model.SyntaxTree)
        {
            model = model.Compilation.GetSemanticModel(syntax.SyntaxTree);
        }
        var failing = FailingPattern.Find(model, syntax, cancellationToken);
        if (failing is { } safeCopy)
        {
            model = safeCopy.Model;
            call = (InvocationExpressionSyntax)ReadBody(safeCopy.Method)!;
        }

        var info = model.GetSymbolInfo(call, cancellationToken);
        if (info.Symbol is IMethodSymbol selected)
        {
            if (!IsFlowStep(selected, symbols))
            {
                return null;
            }

            bool? returnsResult = null;
            if (SymbolEqualityComparer.Default.Equals(selected.ReturnType, method.ReturnType))
            {
                returnsResult = ReturnsResult(selected, symbols);
            }
            return new(lambda, failing?.Node, returnsResult);
        }

        return IsFlowStep(info, symbols) ? new(lambda, failing?.Node, ReturnsResult: null) : null;
    }

    public static ParameterListSyntax? ReadExcessServices(InvocationExpressionSyntax call)
        => call.ArgumentList.Arguments.Count == 1
        && SymbolExtensions.Unwrap(call.ArgumentList.Arguments[0].Expression)
            is ParenthesizedLambdaExpressionSyntax { ParameterList: var parameters }
        && parameters.Parameters.Count > MaxServices
            ? parameters
            : null;

    public static bool ReturnsResult(IMethodSymbol selected, KnownTypeSymbols symbols)
        => selected.OriginalDefinition.Parameters[0].Type
            is INamedTypeSymbol { DelegateInvokeMethod.ReturnType: { } result }
        && LeafOutcomes.ReturnsOutcome(result, symbols);

    public static bool IsFlowStep(SymbolInfo info, KnownTypeSymbols symbols)
        => info.Symbol is { } selected
            ? IsFlowStep(selected, symbols)
            : !info.CandidateSymbols.IsEmpty && info.CandidateSymbols.All(candidate => IsFlowStep(candidate, symbols));

    public static bool IsFlowStepGroup(ImmutableArray<ISymbol> members, KnownTypeSymbols symbols)
        => !members.IsEmpty && members.All(member => IsFlowStep(member, symbols));

    public static bool IsFlowStep(ISymbol symbol, KnownTypeSymbols symbols)
        => symbol is IMethodSymbol { Name: "Step" } called && called.ContainingType.IsDefinition(symbols.Flow);

    internal readonly record struct Body(
        ParenthesizedLambdaExpressionSyntax Lambda,
        SyntaxNode? FailingPattern,
        bool? ReturnsResult);

    public static ExpressionSyntax? ReadBody(MethodDeclarationSyntax method)
    {
        var body =
            method.ExpressionBody?.Expression
            ?? (
                method.Body is { Statements.Count: 1 } block && block.Statements[0] is ReturnStatementSyntax statement
                    ? statement.Expression
                    : null);
        return body is null ? null : SymbolExtensions.Unwrap(body);
    }
}
