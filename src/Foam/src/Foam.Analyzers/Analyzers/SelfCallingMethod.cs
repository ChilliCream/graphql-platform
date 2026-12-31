using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Finds a method outside a step that returns a step and calls itself instead of the factory.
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
            || FindReturnedStep(method, symbols) is not { } type
            || IsStep(method.ContainingType, symbols)
            || !CallsItself(context, call, method))
        {
            return;
        }

        var isInterface = type.IsDefinition(symbols.Step);
        var step = isInterface ? FindStep(context, call, type, symbols) : type;
        var fix = step is null ? null : WriteFactoryCall(FactoryType(step), call);
        if (step is null
            || fix is null
            || !isInterface && step.ContainingType is not null && FindFactory(context, call, fix, symbols) is null)
        {
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.SelfCallingMethod, returned.GetLocation())
                    .What(string.Format(SelfCallingMethod_Analyze_What, method.ContainingType.Name, method.Name))
                    .Guide(SelfCallingMethod_Analyze_Guide)
                    .BuildDiagnostic());
            return;
        }

        if (method.ReturnType.IsTask() && !method.IsAsync)
        {
            // C# infers the record from the factory, and a task of the record is no task of its interface.
            var argument = isInterface ? $"<{type.ToMinimalDisplayString(context.SemanticModel, call.SpanStart)}>" : "";
            fix = $"{method.ReturnType.Name}.FromResult{argument}({fix})";
        }
        var guide = SuggestName(method) is { } suggestion
            ? string.Format(SelfCallingMethod_Analyze_FixSuggestedName, suggestion, fix)
            : string.Format(SelfCallingMethod_Analyze_FixRename, fix);
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.SelfCallingMethod, returned.GetLocation())
                .Step(step.TypeName())
                .What(
                    string.Format(
                        SelfCallingMethod_Analyze_WhatKnownStep,
                        method.ContainingType.Name,
                        method.Name,
                        step.Name))
                .FixWithMessage(fix, guide)
                .BuildDiagnostic());
    }

    public static ExpressionSyntax? FindReturnedExpression(MethodDeclarationSyntax declaration)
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

    // The step with the name of the method, or the interface IStep<T>.
    private static INamedTypeSymbol? FindReturnedStep(IMethodSymbol method, KnownTypeSymbols symbols)
    {
        var type = method.ReturnType.IsTask()
            ? ((INamedTypeSymbol)method.ReturnType).TypeArguments[0]
            : method.ReturnType;
        return
            type is INamedTypeSymbol named
            && (named.Name == method.Name && IsStep(named, symbols) || named.IsDefinition(symbols.Step))
            ? named
            : null;
    }

    // Behind the interface, the step is the only one in sight whose factory takes the call and returns the interface.
    private static INamedTypeSymbol? FindStep(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        INamedTypeSymbol contract,
        KnownTypeSymbols symbols)
    {
        var model = context.SemanticModel;
        var records = model.LookupNamespacesAndTypes(call.SpanStart, name: SymbolExtensions.NameOf(call.Expression));
        var imports = model
            .GetImportScopes(call.SpanStart, context.CancellationToken)
            .SelectMany(static scope => scope.Imports)
            .Select(static import => import.NamespaceOrType)
            .Where(static import => import.Name == "Steps");
        INamedTypeSymbol? step = null;
        var grouped = UnknownStepSuggestions
            .For(model.Compilation, symbols, context.CancellationToken)
            .GroupFactories(SymbolExtensions.NameOf(call.Expression));
        foreach (
            var factory in records
                .Concat(imports)
                .OfType<INamedTypeSymbol>()
                .Select(static type => FlatFactoryType(type.NamespaceName()))
                .Distinct()
                .Concat(grouped))
        {
            if (FindFactory(context, call, WriteFactoryCall(factory, call), symbols) is { } record
                && model.Compilation.ClassifyCommonConversion(record, contract).IsImplicit)
            {
                if (step is not null)
                {
                    return null;
                }
                step = record;
            }
        }
        return step;
    }

    private static INamedTypeSymbol? FindFactory(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        string text,
        KnownTypeSymbols symbols)
    {
        var expression = SyntaxFactory.ParseExpression(text, options: call.SyntaxTree.Options);
        return
            context
                .SemanticModel.GetSpeculativeSymbolInfo(
                    call.SpanStart,
                    expression,
                    SpeculativeBindingOption.BindAsExpression)
                .Symbol
                is IMethodSymbol { ReturnType: INamedTypeSymbol step } method
            && method.HasAttribute(symbols.StepFactoryAttribute)
            ? step
            : null;
    }

    private static string FactoryType(INamedTypeSymbol step)
        => step.ContainingType?.TypeName() ?? FlatFactoryType(step.NamespaceName());

    private static string FlatFactoryType(string ns) => ns.Length == 0 ? "Steps" : ns + ".Steps";

    private static string WriteFactoryCall(string factory, InvocationExpressionSyntax call)
    {
        var name = call.Expression is MemberAccessExpressionSyntax access ? access.Name : call.Expression;
        return $"{factory}.{name}{call.ArgumentList}";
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
