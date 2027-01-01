using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Classifies final composition operations for the independent rule groups.
/// </summary>
internal static class CompositionOperations
{
    public static bool IsHiddenExecution(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        INamedTypeSymbol marker,
        KnownTypeSymbols symbols)
    {
        var invocation =
            !method.IsStatic
            && method.Name is "ExecuteAsync" or "RunAsync" or "SendAsync" or "QueryAsync" or "HandleAsync"
                ? OperationBinding.Read(context.SemanticModel, call, context.CancellationToken) as IInvocationOperation
                : null;
        var receiver = invocation?.Instance?.Type;
        return IsStepExecution(method, receiver, marker, symbols)
            || MochaMessageInspector.IsDispatch(method, receiver, symbols);
    }

    public static bool IsUnexpectedInvocation(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        INamedTypeSymbol marker,
        KnownTypeSymbols symbols)
        => IsFactory(method, symbols)
            ? !CompositionFactoryCheck.IsFactory(method, context.Compilation, symbols)
                && !IsRejectedStep(method.ReturnType, symbols)
                || method.ReducedFrom is not null
                    && call.ArgumentList.Arguments.Count == 1
                    && CompositionOperationTable.Has(method.Name, CompositionOperationFlags.Fluent)
            : !IsFramework(method, marker)
                && (IsComputation(method.ReturnType, symbols) || method.ReturnType.IsDefinition(symbols.Result))
                && !IsPrivateResultInPlanPosition(context, call, method, symbols)
                && !(IsRejectedComposition(context) && IsAssumption(method, symbols, context.CancellationToken));

    private static bool IsPrivateResultInPlanPosition(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        KnownTypeSymbols symbols)
        => PrivateResultMethods.IsCandidate(method, context.ContainingSymbol?.ContainingType, symbols)
        && new PlanPositionCheck(context.SemanticModel, context.Node, symbols, context.CancellationToken)
            .Contains(call);

    // The generator already reports an error on a composition without a plan. A plan can still read a value of a step
    // that is never run, where this is the only error.
    private static bool IsRejectedComposition(SyntaxNodeAnalysisContext context)
        => context.ContainingSymbol?.ContainingType.GetMembers("__FoamSharedPlan").IsEmpty is true;

    public static string? ReadResultProjection(
        SemanticModel model,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        INamedTypeSymbol owner,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (!PrivateResultMethods.IsCandidate(method, owner, symbols))
        {
            return null;
        }

        SyntaxNode value = call;
        while (value.Parent is ParenthesizedExpressionSyntax
            || value.Parent.IsKind(SyntaxKind.SuppressNullableWarningExpression))
        {
            value = value.Parent;
        }
        return value.Parent switch
        {
            LetClauseSyntax => "let",
            LambdaExpressionSyntax { Parent: ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax map } }
                when model.GetSymbolInfo(map, cancellationToken).Symbol is IMethodSymbol { Name: "Map" } operation
                    && operation.ContainingType.IsDefinition(symbols.StepExtensions) => "Map",
            _ => null
        };
    }

    public static bool IsAssumption(IMethodSymbol method, KnownTypeSymbols symbols, CancellationToken cancellationToken)
    {
        method = method.ReducedFrom ?? method;
        return method is { Name: AssumptionInspector.MethodName, Arity: 1 }
            && (
                method.DeclaringSyntaxReferences.FirstOrDefault() is not { } declaration
                || GeneratedTree.IsFromFoam(declaration.SyntaxTree, "Foam.Assumptions.", cancellationToken))
            && HasFoamGenerator(method, symbols)
            && (
                method.IsExtensionMethod
                    ? SymbolEqualityComparer.Default.Equals(
                        method.ContainingType,
                        method.ContainingAssembly.GetTypeByMetadataName(WellKnownTypes.Assumptions))
                    : !method.IsStatic
                        && method.Parameters.IsEmpty
                        && SymbolEqualityComparer.Default.Equals(method.ContainingType, method.ReturnType));
    }

    private static bool HasFoamGenerator(ISymbol symbol, KnownTypeSymbols symbols)
        => symbol
            .GetAttributes()
            .Any(attribute =>
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, symbols.GeneratedCodeAttribute)
                && attribute.ConstructorArguments is { Length: 2 } arguments
                && arguments[0].Value is WellKnownTypes.FactoryGenerator
                && arguments[1].Value is WellKnownTypes.FactoryGeneratorVersion
            );

    public static bool IsFactory(IMethodSymbol method, KnownTypeSymbols symbols)
        => (method.ReducedFrom ?? method).HasAttribute(symbols.StepFactoryAttribute);

    // The generator writes no contract for a step that it reports an error on.
    private static bool IsRejectedStep(ITypeSymbol type, KnownTypeSymbols symbols)
        => type.HasAttribute(symbols.StepAttribute) && !type.HasAttribute(symbols.StepContractAttribute);

    public static bool IsFramework(IMethodSymbol method, INamedTypeSymbol marker)
        => SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, marker.ContainingAssembly);

    /// <summary>
    /// Reports whether a select clause runs a step or an inline result branch instead of projecting a value.
    /// </summary>
    public static bool RunsSelectedStep(
        SemanticModel model,
        SelectClauseSyntax select,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (model.GetTypeInfo(select.Expression, cancellationToken).Type.IsDefinition(symbols.Result)
            && !RunsInlineResult(select.Expression, isArm: false))
        {
            return false;
        }

        if (select.Parent?.Parent is not QueryExpressionSyntax query
            || ReadQueryMethod(model, query, cancellationToken) is not { } method)
        {
            return false;
        }

        return method.Name is "Select" or "SelectMany"
            && method.ContainingType.IsDefinition(symbols.StepExtensions)
            && method.OriginalDefinition.Parameters.Last().Type is INamedTypeSymbol { DelegateInvokeMethod: { } next }
            && next.ReturnType.IsDefinition(symbols.Step);

        bool RunsInlineResult(ExpressionSyntax expression, bool isArm)
        {
            expression = SymbolExtensions.Unwrap(expression);
            switch (expression)
            {
                case PostfixUnaryExpressionSyntax suppression
                    when suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    return RunsInlineResult(suppression.Operand, isArm);
                case ConditionalExpressionSyntax conditional:
                    return RunsInlineResult(conditional.WhenTrue, isArm: true)
                        || RunsInlineResult(conditional.WhenFalse, isArm: true);
                case SwitchExpressionSyntax match:
                    return match.Arms.Any(arm => RunsInlineResult(arm.Expression, isArm: true));
                case InvocationExpressionSyntax invocation
                    when model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol target:
                    if (target.ContainingType.IsDefinition(symbols.Flow) && target.Name is "Ok" or "Error")
                    {
                        return isArm || IsOkOfStep(target, symbols);
                    }
                    if (target.ReturnType.IsDefinition(symbols.Result))
                    {
                        var owner = model.GetEnclosingSymbol(invocation.SpanStart, cancellationToken)?.ContainingType;
                        return PrivateResultMethods.IsCandidate(target, owner, symbols);
                    }
                    goto default;
                default:
                    return isArm
                        && model.GetTypeInfo(expression, cancellationToken).Type is { } type
                        && !type.IsDefinition(symbols.Result)
                        && IsComputation(type, symbols);
            }
        }
    }

    public static IMethodSymbol? ReadQueryMethod(
        SemanticModel model,
        QueryExpressionSyntax query,
        CancellationToken cancellationToken)
    {
        var body = query.Body;
        while (body.Continuation is { } continuation)
        {
            body = continuation.Body;
        }

        // A clause can supply the result selector itself, or make an identity select redundant.
        var method = model.GetSymbolInfo(body.SelectOrGroup, cancellationToken).Symbol as IMethodSymbol;
        if (method is null && body.Clauses.LastOrDefault() is { } clause)
        {
            method = model.GetQueryClauseInfo(clause, cancellationToken).OperationInfo.Symbol as IMethodSymbol;
        }

        return method?.GetConstructedReducedFrom() ?? method;
    }

    public static bool IsOkOfStep(IMethodSymbol? method, KnownTypeSymbols symbols)
        => method is { Name: "Ok", Arity: 2 } && method.ContainingType.IsDefinition(symbols.Flow);

    public static bool IsGeneratedResultConversion(IMethodSymbol? method, KnownTypeSymbols symbols)
    {
        if (method is not { MethodKind: MethodKind.Conversion, Parameters.Length: 1 }
            || !method.ReturnType.IsDefinition(symbols.Result))
        {
            return false;
        }

        foreach (var attribute in method.GetAttributes())
        {
            if (attribute.AttributeClass is
                {
                    Name: "CompilerGeneratedAttribute",
                    Arity: 0,
                    ContainingType: null,
                    ContainingNamespace:
                    {
                        Name: "CompilerServices",
                        ContainingNamespace:
                        {
                            Name: "Runtime",
                            ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
                        }
                    }
                })
            {
                return IsComputation(method.Parameters[0].Type, symbols);
            }
        }
        return false;
    }

    public static ITypeSymbol? ReadMapStepProjection(
        SemanticModel model,
        ExpressionSyntax expression,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        expression = SymbolExtensions.Unwrap(expression);
        SyntaxNode value = expression;
        while (
            value.Parent is ParenthesizedExpressionSyntax
            || value.Parent.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            value = value.Parent;
        }
        if (value.Parent is LambdaExpressionSyntax lambda && lambda.Body == value)
        {
            value = lambda;
        }
        else if (expression is not (SimpleNameSyntax or MemberAccessExpressionSyntax))
        {
            return null;
        }

        if (value.Parent is not ArgumentSyntax
            {
                Parent: ArgumentListSyntax { Arguments.Count: 1, Parent: InvocationExpressionSyntax map }
            })
        {
            return null;
        }

        return model.GetSymbolInfo(map, cancellationToken).Symbol is IMethodSymbol { Name: "Map" } projection
            && projection.ContainingType.IsDefinition(symbols.StepExtensions)
            && model.GetSymbolInfo(expression, cancellationToken).Symbol is IMethodSymbol { ReturnType: var returned }
            && (IsComputation(returned, symbols) || returned.IsDefinition(symbols.Failure))
            ? returned
            : null;
    }

    public static bool IsComputation(ITypeSymbol? type, KnownTypeSymbols symbols)
        => type is not null
        && (type.IsDefinition(symbols.Step) || type.AllInterfaces.Any(i => i.IsDefinition(symbols.Step)));

    private static bool IsStepExecution(
        IMethodSymbol method,
        ITypeSymbol? receiver,
        INamedTypeSymbol marker,
        KnownTypeSymbols symbols)
        => method.Name switch
        {
            "ExecuteAsync" or "RunAsync" when method.ContainingType.IsDefinition(symbols.StepRuntime) => true,
            "Execute" => method
                .ContainingType.GetAttributes()
                .Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, marker)),
            "ExecuteAsync" => method.ImplementsInterfaceMethod(
                receiver,
                symbols.FindStepExecutorIn(marker.ContainingAssembly)),
            "RunAsync" => method.ImplementsInterfaceMethod(receiver, symbols.FindStepIn(marker.ContainingAssembly)),
            "InvokeAsync" or "CallAsync" => method.ContainingType.IsDefinition(symbols.StepContext),
            _ => false
        };
}
