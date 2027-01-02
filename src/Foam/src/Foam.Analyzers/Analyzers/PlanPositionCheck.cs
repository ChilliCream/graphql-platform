using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analyzers;

internal sealed class PlanPositionCheck(
    SemanticModel model,
    SyntaxNode execute,
    KnownTypeSymbols symbols,
    CancellationToken cancellationToken,
    Func<ExpressionSyntax, IMethodSymbol?>? readMethod = null,
    Func<SyntaxNode, bool>? hasCompilerError = null)
{
    private readonly Dictionary<SyntaxNode, bool> _positions = [];

    public bool Contains(SyntaxNode node)
    {
        if (!_positions.TryGetValue(node, out var isPlan))
        {
            isPlan = node.Parent switch
            {
                ArrowExpressionClauseSyntax arrow => arrow.Parent == execute,
                ReturnStatementSyntax statement => statement
                    .Ancestors()
                    .First(static ancestor =>
                        ancestor
                            is AnonymousFunctionExpressionSyntax
                                or LocalFunctionStatementSyntax
                                or MethodDeclarationSyntax
                    ) switch
                {
                    AnonymousFunctionExpressionSyntax lambda => Contains(lambda),
                    var body => body == execute
                },
                SelectClauseSyntax select
                    when CompositionOperations.RunsSelectedStep(model, select, symbols, cancellationToken) => Contains(
                    select.Parent!),
                FromClauseSyntax
                or WhereClauseSyntax
                or QueryBodySyntax
                or QueryExpressionSyntax
                or QueryContinuationSyntax
                or ParenthesizedExpressionSyntax => Contains(node.Parent),
                PostfixUnaryExpressionSyntax suppression
                    when suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression) => Contains(suppression),
                CastExpressionSyntax cast
                    when cast.Expression == node
                        && (
                            model.GetTypeInfo(cast.Type, cancellationToken).Type.IsDefinition(symbols.Step)
                            || OperationBinding.Read(model, cast, cancellationToken)
                                is IDelegateCreationOperation { Target: IMethodReferenceOperation }) => Contains(cast),
                ConditionalExpressionSyntax conditional when conditional.Condition != node => Contains(conditional),
                SwitchExpressionArmSyntax arm when arm.Expression == node => Contains(arm.Parent!),
                AnonymousFunctionExpressionSyntax lambda when lambda.Body == node => Contains(lambda),
                ArgumentSyntax argument when argument.Parent is ArgumentListSyntax { Parent: ExpressionSyntax call } =>
                    IsPlanArgument(call, argument) && Contains(call),
                MemberAccessExpressionSyntax member
                    when member.Expression == node
                        && member.Parent is InvocationExpressionSyntax call
                        && call.Expression == member => IsPlanReceiver(call) && Contains(call),
                _ => false
            };
            _positions.Add(node, isPlan);
        }
        return isPlan;
    }

    public static bool IsFrameworkOperation(IMethodSymbol method, KnownTypeSymbols symbols)
        => (
            method.ContainingType.IsDefinition(symbols.Flow)
            || method.ContainingType.IsDefinition(symbols.StepExtensions))
        && CompositionOperationTable.Find(method.Name) is not null;

    private IMethodSymbol? GetMethod(ExpressionSyntax expression)
        => readMethod is null
            ? model.GetSymbolInfo(expression, cancellationToken).Symbol as IMethodSymbol
            : readMethod(expression);

    private bool IsPlanReceiver(InvocationExpressionSyntax call)
        => GetMethod(call) switch
        {
            { ReducedFrom: { Parameters.Length: > 0 } definition } method => IsFrameworkOperation(method, symbols)
                || definition.OriginalDefinition.Parameters[0].Type.IsDefinition(symbols.Step)
                    && CompositionFactoryCheck.IsFactory(method, model.Compilation, symbols),
            null => hasCompilerError?.Invoke(call) == true,
            _ => false
        };

    private bool IsPlanArgument(ExpressionSyntax call, ArgumentSyntax argument)
    {
        if (GetMethod(call) is not { } method)
        {
            return hasCompilerError?.Invoke(call) == true;
        }
        if (FindParameter(method, argument) is not { } parameter)
        {
            return false;
        }
        if (call is BaseObjectCreationExpressionSyntax)
        {
            return method.ContainingType.HasAttribute(symbols.StepContractAttribute)
                && parameter.Type.IsDefinition(symbols.Step);
        }
        if (CompositionOperations.IsOkOfStep(method, symbols))
        {
            return true;
        }
        if (!IsFrameworkOperation(method, symbols))
        {
            return parameter.Type.IsDefinition(symbols.Step)
                && CompositionFactoryCheck.IsFactory(method, model.Compilation, symbols);
        }
        if (parameter.Type.IsDefinition(symbols.Step))
        {
            return true;
        }
        return method.Name switch
        {
            "Then" or "Do" or "OrElse" or "Where" => true,
            "SelectMany" => parameter.Name == "bind",
            "ForEach" or "ParallelForEach" or "Using" => parameter.Name is "body" or "release",
            _ => false
        };
    }

    private static IParameterSymbol? FindParameter(IMethodSymbol method, ArgumentSyntax argument)
    {
        // The original definition distinguishes a value of type T from an IStep<T> operand.
        var original = (method.ReducedFrom ?? method).OriginalDefinition;
        if (argument.NameColon is { Name.Identifier.ValueText: var name })
        {
            return original.Parameters.FirstOrDefault(parameter => parameter.Name == name);
        }
        var index = ((ArgumentListSyntax)argument.Parent!).Arguments.IndexOf(argument);
        if (method.ReducedFrom is not null)
        {
            index++;
        }
        return index >= 0 && index < original.Parameters.Length ? original.Parameters[index] : null;
    }
}
