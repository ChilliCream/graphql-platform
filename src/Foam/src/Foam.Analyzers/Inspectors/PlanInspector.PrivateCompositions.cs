using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    private CallOperationInfo? ReadPrivateCompositionCall(InvocationExpressionSyntax call)
    {
        if (privateCompositions?.Find(call, context) is not { } composition)
        {
            return null;
        }

        var operands = OperandInspector.ReadCall(call, _methodStart);
        var args = call.ArgumentList.Arguments;
        var arguments = new CallArgumentInfo[args.Count];
        for (var i = 0; i < args.Count; i++)
        {
            var argument = args[i];
            var value = argument.Expression;
            var variable = _values.FindReference(value);
            arguments[i] = new(
                At(value),
                argument.NameColon?.Name.Identifier.ValueText,
                variable,
                variable is not null || value is LiteralExpressionSyntax ? null : Read(value),
                Value: _values.Read(value))
            {
                Source = Source(value),
                Operand = operands.Arguments[i]
            };
        }
        return new(At(call), call.Expression.ToString(), new(arguments), _calls++)
        {
            PrivateComposition = composition,
            ExpressionOperands = operands,
            Source = Source(call)
        };
    }

    private ContinuationOperationInfo? ReadPrivateCompositionGroup(
        PlanOperationKind kind,
        LocationInfo site,
        ExpressionSyntax expression,
        PlanOperationInfo first,
        ContinuationOperandsInfo operands)
    {
        if (privateCompositions?.Find(expression, context) is not { } composition)
        {
            return null;
        }

        var factoryOperands = OperandInspector.ReadCall(expression, _methodStart);
        var input = Declare(expression.GetFirstToken(), "$input", PlanRole.Source, 1);
        var argument = new CallArgumentInfo(At(expression), null, input.Reference, null)
        {
            Operand = factoryOperands.Expression
        };
        var call = new CallOperationInfo(At(expression), expression.ToString(), new([argument]), _calls++)
        {
            ExpressionOperands = factoryOperands,
            PrivateComposition = composition,
            IsFactoryMethodGroup = true
        };
        return new(kind, site, new([first, call]), input.Name)
        {
            Syntax = new() { Form = PlanForm.MethodGroup, Locals = new([input]) },
            AuthoredOperands = operands
        };
    }
}
