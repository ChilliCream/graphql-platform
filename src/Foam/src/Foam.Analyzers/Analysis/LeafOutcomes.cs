using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
        => Read(syntax.ExpressionBody?.Expression, syntax.Body, BindingPhase.Provisional);

    public List<ExpressionSyntax> ReadProvisional(LambdaExpressionSyntax syntax)
        => Read(syntax.ExpressionBody, syntax.Block, BindingPhase.Provisional);

    public List<ExpressionSyntax> ReadBound(SyntaxNode syntax, bool droppingResult = false, bool noValue = false)
        => syntax is LambdaExpressionSyntax lambda
            ? Read(lambda.ExpressionBody, lambda.Block, BindingPhase.Final, droppingResult, noValue)
            : Read(
                ((MethodDeclarationSyntax)syntax).ExpressionBody?.Expression,
                ((MethodDeclarationSyntax)syntax).Body,
                BindingPhase.Final,
                droppingResult,
                noValue);

    // A generated instance method can replace an extension that binds successfully in the first pass.
    public bool MayChangeBinding(ExpressionSyntax outcome)
        => model.GetTypeInfo(outcome, cancellationToken).Type is { TypeKind: TypeKind.Error }
        || outcome
            .DescendantNodesAndSelf(static node => node is not AnonymousFunctionExpressionSyntax)
            .OfType<InvocationExpressionSyntax>()
            .Any(call =>
                model.GetSymbolInfo(call, cancellationToken).Symbol switch
                {
                    null => true,
                    IMethodSymbol { ReducedFrom: not null, ReceiverType: { } receiver } => HasPartialReceiver(
                        call,
                        receiver),
                    _ => false
                }
            );

    private bool HasPartialReceiver(InvocationExpressionSyntax call, ITypeSymbol receiver)
    {
        var type = call.Expression is MemberAccessExpressionSyntax access
            ? model.GetTypeInfo(access.Expression, cancellationToken).Type ?? receiver
            : receiver;
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (HasPartialDeclaration(current))
            {
                return true;
            }
        }
        return type.AllInterfaces.Any(HasPartialDeclaration);

        bool HasPartialDeclaration(ITypeSymbol candidate)
            => candidate.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax(cancellationToken) is TypeDeclarationSyntax declaration
                && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
            );
    }

    private List<ExpressionSyntax> Read(
        ExpressionSyntax? expression,
        BlockSyntax? body,
        BindingPhase phase,
        bool droppingResult = false,
        bool noValue = false)
    {
        var outcomes = new List<ExpressionSyntax>();
        if (expression is not null)
        {
            Collect(expression);
        }
        else if (body is not null)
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
                case AssignmentExpressionSyntax when noValue:
                    return;
                case BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } creation
                    when noValue
                        && SymbolEqualityComparer.Default.Equals(
                            model.GetTypeInfo(creation, cancellationToken).Type,
                            symbols.ValueTask):
                    Collect(creation.ArgumentList.Arguments[0].Expression);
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
                case BinaryExpressionSyntax choice when droppingResult && choice.IsKind(SyntaxKind.CoalesceExpression):
                    // A nullable result on the left can give the whole expression a result type.
                    outcomes.Add(choice);
                    Collect(choice.Left);
                    Collect(choice.Right);
                    return;
                case CastExpressionSyntax cast when droppingResult && IsWideningCast(cast):
                    Collect(cast.Expression);
                    return;
                case AwaitExpressionSyntax awaited
                    when droppingResult
                        && SymbolExtensions.Unwrap(awaited.Expression) is InvocationExpressionSyntax factory
                        && IsTaskResultFactory(factory, phase):
                    Collect(factory.ArgumentList.Arguments[0].Expression);
                    return;
                case InvocationExpressionSyntax call when IsTaskResultFactory(call, phase):
                    Collect(call.ArgumentList.Arguments[0].Expression);
                    return;
                default:
                    outcomes.Add(outcome);
                    return;
            }
        }
    }

    public bool IsWideningCast(CastExpressionSyntax cast)
        => model.GetTypeInfo(cast.Type, cancellationToken).Type is { } target
        && model.ClassifyConversion(cast.Expression, target) is { IsImplicit: true } conversion
        && (conversion.IsBoxing || conversion.IsReference);

    private bool IsTaskResultFactory(InvocationExpressionSyntax call, BindingPhase phase)
    {
        if (call.ArgumentList.Arguments.Count != 1
            || SymbolExtensions.NameOf(call.Expression) != "FromResult")
        {
            return false;
        }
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
