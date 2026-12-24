using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Infers the result of a composition whose factory operands are available for linking.
/// </summary>
internal sealed class ComposedReceiverType(
    InspectionContext context,
    INamedTypeSymbol step,
    Func<InvocationExpressionSyntax, PlanOperationInfo, ITypeSymbol?> readOperand,
    Func<CallOperationInfo, (ITypeSymbol Input, ITypeSymbol Value)?> readMethodGroup)
{
    private readonly Dictionary<ExpressionSyntax, TypeSyntax> _replacements = [];

    public static bool IsSupported(ExpressionSyntax expression, PlanOperationInfo operation)
        => expression is QueryExpressionSyntax && operation.Kind == Sequence
        || operation.Kind is Bind or Do && expression is BinaryExpressionSyntax or InvocationExpressionSyntax;

    public INamedTypeSymbol? Infer(ExpressionSyntax expression, PlanOperationInfo operation)
    {
        if (!Visit(expression, operation) || _replacements.Count == 0)
        {
            return null;
        }

        // Keep the authored operators, continuations and query projections so the
        // compiler determines their result, including the types of range variables.
        var probe = expression.ReplaceNodes(
            _replacements.Keys,
            (original, _) => SyntaxFactory.DefaultExpression(_replacements[original]));
        var info = context.SemanticModel.GetSpeculativeTypeInfo(
            expression.SpanStart,
            probe,
            SpeculativeBindingOption.BindAsExpression);
        return
            info.Type is INamedTypeSymbol inferred
            && SymbolEqualityComparer.Default.Equals(inferred.OriginalDefinition, step)
            && IsClosed(inferred.TypeArguments[0])
            ? inferred
            : null;
    }

    private bool Visit(ExpressionSyntax expression, PlanOperationInfo operation)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        expression = SymbolExtensions.Unwrap(expression);
        switch (expression)
        {
            case BinaryExpressionSyntax binary when operation.Kind is Bind or Do:
                return Visit(binary.Left, operation.Children[0])
                    && VisitContinuation(binary.Right, operation.Children[1]);
            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } invocation
                when operation.Kind is Bind or Do && invocation.ArgumentList.Arguments.Count == 1:
                return Visit(member.Expression, operation.Children[0])
                    && (
                        operation.Children[1].Kind == Select
                        || VisitContinuation(invocation.ArgumentList.Arguments[0].Expression, operation.Children[1]));
            case QueryExpressionSyntax query when operation.Kind == Sequence:
                if (!Visit(query.FromClause.Expression, operation.Children[0].Children[0]))
                {
                    return false;
                }
                for (var i = 0; i < query.Body.Clauses.Count; i++)
                {
                    var clause = operation.Children[i + 1];
                    if (clause.Kind == Unknown
                        || query.Body.Clauses[i] is FromClauseSyntax from && !Visit(from.Expression, clause.Children[0])
                        || query.Body.Clauses[i] is WhereClauseSyntax where
                            && !Visit(where.Condition, clause.Children[0]))
                    {
                        return false;
                    }
                }
                return true;
            case InvocationExpressionSyntax call
                when operation.Kind == Call && readOperand(call, operation) is { } operand:
                if (!IsClosed(operand) || !Replace(call, step.Construct(operand)))
                {
                    return false;
                }
                return true;
            case IdentifierNameSyntax
            or MemberAccessExpressionSyntax
                when operation is CallOperationInfo { IsFactoryMethodGroup: true } methodGroup
                    && readMethodGroup(methodGroup) is { } method
                    && context.Symbols.Func is { } func:
                if (!IsClosed(method.Input)
                    || !IsClosed(method.Value)
                    || !Replace(expression, func.Construct(method.Input, step.Construct(method.Value))))
                {
                    return false;
                }
                return true;
            default:
                return operation.Kind is Call or Variable or Ok or Fail;
        }
    }

    private bool VisitContinuation(ExpressionSyntax expression, PlanOperationInfo operation)
        => Visit(
            SymbolExtensions.Unwrap(expression) is LambdaExpressionSyntax { Body: ExpressionSyntax body }
                ? body
                : expression,
            operation);

    private bool Replace(ExpressionSyntax expression, ITypeSymbol replacement)
    {
        if (ReadTypeName(context.SemanticModel, expression.SpanStart, replacement) is not { } type)
        {
            return false;
        }

        _replacements.Add(expression, type);
        return true;
    }

    internal static TypeSyntax? ReadTypeName(SemanticModel model, int position, ITypeSymbol symbol)
    {
        if (symbol.TypeKind is TypeKind.Error or TypeKind.Dynamic || symbol.IsAnonymousType)
        {
            return null;
        }

        if (GeneratedTypeNames.For(model.Compilation).Write(symbol, out _, out var aliases) is not { } text)
        {
            return null;
        }

        var name = SyntaxFactory.ParseTypeName(text);
        if (aliases is not null)
        {
            return name;
        }

        var resolved = model.GetSpeculativeTypeInfo(position, name, SpeculativeBindingOption.BindAsTypeOrNamespace);
        return SymbolEqualityComparer.Default.Equals(resolved.Type, symbol) ? name : null;
    }

    private static bool IsClosed(ITypeSymbol type)
        => type.TypeKind is not (TypeKind.Error or TypeKind.Dynamic)
        && !type.IsAnonymousType
        && !SymbolExtensions.HasOpenType(type);
}
