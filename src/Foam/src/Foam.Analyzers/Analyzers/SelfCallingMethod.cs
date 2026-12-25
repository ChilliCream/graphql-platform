using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Finds a method outside a step that has the name of the step it returns and calls itself instead of the factory.
/// </summary>
internal static class SelfCallingMethod
{
    public static void Analyze(SyntaxNodeAnalysisContext context, KnownTypeSymbols symbols)
    {
        // The syntax and the signature rule out almost every method before its body is bound.
        var declaration = (MethodDeclarationSyntax)context.Node;
        if (FindReturnedExpression(declaration) is not { } returned
            || FindCall(returned) is not { } call
            || SymbolExtensions.NameOf(call.Expression) != declaration.Identifier.ValueText
            || context.ContainingSymbol is not IMethodSymbol method
            || FindStep(method, symbols) is not { } step
            || IsStep(method.ContainingType, symbols)
            || !CallsItself(context, call, method))
        {
            return;
        }

        var name = call.Expression is MemberAccessExpressionSyntax access ? access.Name : call.Expression;
        var ns = step.NamespaceName();
        var factory = $"{(ns.Length == 0 ? "" : ns + ".")}Steps.{name}{call.ArgumentList}";
        var fix =
            method.ReturnType.IsTask() && !method.IsAsync ? $"{method.ReturnType.Name}.FromResult({factory})" : factory;
        var example = SuggestName(method) is { } suggestion ? $", such as '{suggestion}'," : ",";
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.SelfCallingMethod, returned.GetLocation())
                .Step(step.TypeName())
                .What(
                    $"'{method.ContainingType.Name}.{method.Name}' calls itself and never creates the step '{step.Name}'.")
                .FixWithMessage(fix, $"Give the method another name{example} or write '{fix}'.")
                .BuildDiagnostic());
    }

    private static ExpressionSyntax? FindReturnedExpression(MethodDeclarationSyntax declaration)
        => declaration switch
        {
            { ExpressionBody.Expression: var expression } => expression,
            { Body.Statements: { Count: 1 } statements } => (statements[0] as ReturnStatementSyntax)?.Expression,
            _ => null
        };

    private static InvocationExpressionSyntax? FindCall(ExpressionSyntax returned)
    {
        var expression = SymbolExtensions.Unwrap(returned);
        if (expression is AwaitExpressionSyntax awaited)
        {
            expression = SymbolExtensions.Unwrap(awaited.Expression);
        }
        return expression as InvocationExpressionSyntax;
    }

    private static INamedTypeSymbol? FindStep(IMethodSymbol method, KnownTypeSymbols symbols)
    {
        var type = method.ReturnType.IsTask()
            ? ((INamedTypeSymbol)method.ReturnType).TypeArguments[0]
            : method.ReturnType;
        return type is INamedTypeSymbol named && named.Name == method.Name && IsStep(named, symbols) ? named : null;
    }

    private static bool IsStep(INamedTypeSymbol type, KnownTypeSymbols symbols)
        => type.GetAttributes().Any(attribute => symbols.IsStep(attribute.AttributeClass));

    private static bool CallsItself(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method)
    {
        // The same method on another object can end, as in a chain of handlers.
        if (!method.IsStatic
            && call.Expression
                is not (SimpleNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }))
        {
            return false;
        }

        var target = context.SemanticModel.GetSymbolInfo(call, context.CancellationToken).Symbol;
        return SymbolEqualityComparer.Default.Equals(
            target?.OriginalDefinition,
            method.PartialDefinitionPart ?? method);
    }

    // The first word of RenameProject is Rename. A name of one word has no shorter form.
    private static string? SuggestName(IMethodSymbol method)
    {
        var name = method.Name;
        for (var i = 1; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
            {
                var word = name.Substring(0, i);
                return method.ContainingType.GetMembers(word).IsEmpty ? word : null;
            }
        }
        return null;
    }
}
