using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Puts what the semantic read found out onto the nodes and operands that it is about, so that lowering reads it from
/// the node it holds.
/// </summary>
internal sealed class PlanSemanticAttachment(
    IReadOnlyList<PlanNodeCallTargetInfo> calls,
    EquatableArray<ComputedPlanTypeInfo> computedTypes,
    IReadOnlyList<PlanNodeTypedExpressionInfo> expressions,
    IReadOnlyCollection<TextSpan>? delegateMethodGroups,
    IReadOnlyCollection<TextSpan>? dynamicConditions)
{
    public const string ConditionSuffix = ".condition";

    private readonly Dictionary<string, PlanNodeCallTargetInfo> _calls = ReadCalls(calls);
    private readonly Dictionary<string, ComputedPlanTypeInfo> _computed = ReadComputed(computedTypes);
    private readonly Dictionary<TextSpan, PlanNodeTypedExpressionInfo> _expressions = ReadExpressions(expressions);

    public PlanOperationInfo Attach(PlanOperationInfo node)
    {
        var children = new PlanOperationInfo[node.FlowChildren.Count];
        for (var i = 0; i < children.Length; i++)
        {
            children[i] = Attach(node.FlowChildren[i]);
        }

        var attached = node with
        {
            FlowChildren = new(children),
            CallTarget = _calls.TryGetValue(node.Address, out var call) ? call : null,
            ComputedType = _computed.TryGetValue(node.Address, out var computed) ? computed : null,
            ExpressionOperands = AttachOperands(node.ExpressionOperands)
        };
        return attached switch
        {
            ProvideOperationInfo provide => provide with { ResourceOperand = AttachOrNull(provide.ResourceOperand) },
            ChoiceOperationInfo { SwitchOperands: { } match } choice => choice with
            {
                SwitchOperands = match with { Subject = Attach(match.Subject) }
            },
            ChoiceOperationInfo { ConditionalOperands: { } conditional } choice => choice with
            {
                ConditionalOperands = conditional with
                {
                    IsDynamic = dynamicConditions?.Contains(conditional.Condition.Span) == true,
                    PatternSubject = conditional.PatternSubject is { } subject ? Attach(subject) : null,
                    UsesTrueOperator = _computed.ContainsKey(node.Address + ConditionSuffix)
                }
            },
            ForEachOperationInfo loop => loop with
            {
                ComputedItemType = _computed.TryGetValue(node.Address + ForEachTypes.ItemSuffix, out var item)
                    ? item
                    : null
            },
            _ => attached
        };
    }

    private ExpressionOperandsInfo? AttachOperands(ExpressionOperandsInfo? operands)
    {
        if (operands is null)
        {
            return null;
        }

        var arguments = new OperandInfo[operands.Arguments.Count];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = Attach(operands.Arguments[i]);
        }

        return operands with { Arguments = new(arguments) };
    }

    private OperandInfo? AttachOrNull(OperandInfo? operand) => operand is null ? null : Attach(operand);

    private OperandInfo Attach(OperandInfo operand)
        => operand with
        {
            Typed = _expressions.TryGetValue(operand.Span, out var typed) ? typed : null,
            IsDelegateMethodGroup = delegateMethodGroups?.Contains(operand.Span) == true
        };

    private SelectorInfo Attach(SelectorInfo selector)
        => selector with { Type = _expressions.TryGetValue(selector.Span, out var typed) ? typed.Type : null };

    private static Dictionary<string, PlanNodeCallTargetInfo> ReadCalls(IReadOnlyList<PlanNodeCallTargetInfo> calls)
    {
        var targets = new Dictionary<string, PlanNodeCallTargetInfo>(calls.Count, StringComparer.Ordinal);
        foreach (var call in calls)
        {
            targets.Add(call.Address, call);
        }

        return targets;
    }

    private static Dictionary<string, ComputedPlanTypeInfo> ReadComputed(EquatableArray<ComputedPlanTypeInfo> types)
    {
        var computed = new Dictionary<string, ComputedPlanTypeInfo>(types.Count, StringComparer.Ordinal);
        foreach (var type in types)
        {
            computed.Add(type.Address, type);
        }

        return computed;
    }

    private static Dictionary<TextSpan, PlanNodeTypedExpressionInfo> ReadExpressions(
        IReadOnlyList<PlanNodeTypedExpressionInfo> expressions)
    {
        var typed = new Dictionary<TextSpan, PlanNodeTypedExpressionInfo>();
        foreach (var expression in expressions)
        {
            if (!typed.ContainsKey(expression.Span))
            {
                typed.Add(expression.Span, expression);
            }
        }

        return typed;
    }
}
