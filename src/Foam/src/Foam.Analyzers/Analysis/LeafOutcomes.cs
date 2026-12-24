using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the expressions that can leave a leaf as its result.
/// </summary>
internal sealed class LeafOutcomes(SemanticModel model, KnownTypeSymbols symbols, CancellationToken cancellationToken)
{
    private enum BindingPhase
    {
        Provisional,
        Final
    }

    /// <summary>
    /// Reports whether the authored signature returns an outcome, rather than a plain value.
    /// </summary>
    public static bool ReturnsOutcome(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        if (ExecutionMethod.TaskKind(type) != ExecutionMethodKind.Sync
            && type is INamedTypeSymbol { Arity: 1 } task)
        {
            type = task.TypeArguments[0];
        }
        return type.IsDefinition(symbols.Result);
    }

    public List<ExpressionSyntax> ReadProvisional(MethodDeclarationSyntax syntax)
        => Read(syntax, BindingPhase.Provisional);

    public List<ExpressionSyntax> ReadBound(MethodDeclarationSyntax syntax) => Read(syntax, BindingPhase.Final);

    private List<ExpressionSyntax> Read(MethodDeclarationSyntax syntax, BindingPhase phase)
    {
        var outcomes = new List<ExpressionSyntax>();
        if (syntax.ExpressionBody is { } expression)
        {
            Collect(expression.Expression);
        }
        else if (syntax.Body is { } body)
        {
            foreach (
                var node in body.DescendantNodes(static n =>
                    n is not (ExpressionSyntax or LocalFunctionStatementSyntax)
                ))
            {
                if (node is ReturnStatementSyntax { Expression: { } result })
                {
                    Collect(result);
                }
            }
        }
        return outcomes;

        void Collect(ExpressionSyntax expression)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = SymbolExtensions.Unwrap(expression);
            switch (outcome)
            {
                case ThrowExpressionSyntax:
                    return;
                case ConditionalExpressionSyntax choice:
                    Collect(choice.WhenTrue);
                    Collect(choice.WhenFalse);
                    return;
                case SwitchExpressionSyntax match:
                    foreach (var arm in match.Arms)
                    {
                        Collect(arm.Expression);
                    }
                    return;
                case InvocationExpressionSyntax call
                    when call.ArgumentList.Arguments.Count == 1
                        && SymbolExtensions.NameOf(call.Expression) == "FromResult"
                        && IsTaskResultFactory(call, phase):
                    Collect(call.ArgumentList.Arguments[0].Expression);
                    return;
                default:
                    outcomes.Add(outcome);
                    return;
            }
        }
    }

    private bool IsTaskResultFactory(InvocationExpressionSyntax call, BindingPhase phase)
    {
        if (IsFrameworkFactory(model.GetSymbolInfo(call, cancellationToken).Symbol))
        {
            return true;
        }

        // Generated factories in the argument can change overload resolution. The
        // member group includes framework overloads that Roslyn cannot select yet.
        if (phase == BindingPhase.Provisional)
        {
            foreach (var candidate in model.GetMemberGroup(call.Expression, cancellationToken))
            {
                if (IsFrameworkFactory(candidate))
                {
                    return true;
                }
            }
        }
        return false;

        bool IsFrameworkFactory(ISymbol? symbol)
        {
            if (symbol
                is not IMethodSymbol
                {
                    Name: "FromResult",
                    IsStatic: true,
                    Arity: 1,
                    Parameters.Length: 1,
                    ContainingType: { } type
                })
            {
                return false;
            }

            return SymbolEqualityComparer.Default.Equals(type, symbols.Task)
                || SymbolEqualityComparer.Default.Equals(type, symbols.ValueTask);
        }
    }
}
