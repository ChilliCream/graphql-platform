using System.Globalization;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Builds the plan that leaves analysis: the same tree, where each node has its address and only the facts that the
/// semantic read and lowering read.
/// </summary>
/// <remarks>
/// The plan is compared on every edit. A fact that only analysis reads, such as the contract of a callee, would
/// generate every caller again when it changes. So each method names what its record keeps, and
/// <see cref="PlanOperationInfo.Analyzed"/> what every node keeps. A required value that no later stage reads is empty.
/// </remarks>
internal sealed class PlanBuilder : PlanOperationVisitor<AnalyzedNodeInfo, PlanOperationInfo>
{
    private static readonly PlanBuilder s_instance = new();
    private static readonly OperandInfo s_emptyOperand = new(default, OperandFlags.None);

    private PlanBuilder() { }

    public override PlanOperationInfo VisitCall(CallOperationInfo node, AnalyzedNodeInfo analyzed)
        => new CallOperationInfo(default, null, default, -1)
        {
            IsFactoryMethodGroup = node.IsFactoryMethodGroup,
            PrivateTypeArguments = node.PrivateTypeArguments,
            HasAuthoredBindingError = node.HasAuthoredBindingError,
            Analyzed = analyzed
        };

    public override PlanOperationInfo VisitChoice(ChoiceOperationInfo node, AnalyzedNodeInfo analyzed)
        => new ChoiceOperationInfo(default, default)
        {
            FailureBinding = node.FailureBinding,
            ConditionalOperands = node.ConditionalOperands,
            SwitchOperands = node.SwitchOperands,
            Analyzed = analyzed
        };

    public override PlanOperationInfo VisitContinuation(ContinuationOperationInfo node, AnalyzedNodeInfo analyzed)
        => new ContinuationOperationInfo(node.OperationKind, default, default)
        {
            AuthoredOperands = node.AuthoredOperands is { } operands
                ? new(s_emptyOperand)
                {
                    Body = operands.Body,
                    ActionType = operands.ActionType,
                    ProjectionDelegate = operands.ProjectionDelegate
                }
                : null,
            Analyzed = analyzed
        };

    public override PlanOperationInfo VisitFail(FailOperationInfo node, AnalyzedNodeInfo analyzed)
        => new FailOperationInfo(default, node.Type) { ConversionType = node.ConversionType, Analyzed = analyzed };

    public override PlanOperationInfo VisitFailureRead(FailureReadOperationInfo node, AnalyzedNodeInfo analyzed)
        => new FailureReadOperationInfo(default, "") { Analyzed = analyzed };

    public override PlanOperationInfo VisitFinally(FinallyOperationInfo node, AnalyzedNodeInfo analyzed)
        => new FinallyOperationInfo(default, default) { Analyzed = analyzed };

    public override PlanOperationInfo VisitFlow(FlowOperationInfo node, AnalyzedNodeInfo analyzed)
        => new FlowOperationInfo { Analyzed = analyzed };

    public override PlanOperationInfo VisitForEach(ForEachOperationInfo node, AnalyzedNodeInfo analyzed)
        => new ForEachOperationInfo(default, default, "", node.ItemType, null, null, "", node.SourceOperand)
        {
            LimitOperand = node.LimitOperand,
            IsParallel = node.IsParallel,
            Analyzed = analyzed
        };

    public override PlanOperationInfo VisitHandwrittenCall(HandwrittenCallOperationInfo node, AnalyzedNodeInfo analyzed)
        => new HandwrittenCallOperationInfo(default, null, node.Type) { Analyzed = analyzed };

    public override PlanOperationInfo VisitProjection(ProjectionOperationInfo node, AnalyzedNodeInfo analyzed)
        => new ProjectionOperationInfo(node.OperationKind, default, null, null, null)
        {
            ValueOperand = node.ValueOperand,
            Analyzed = analyzed
        };

    public override PlanOperationInfo VisitProvide(ProvideOperationInfo node, AnalyzedNodeInfo analyzed)
        => new ProvideOperationInfo(default, null, node.Type, default)
        {
            ResourceOperand = node.ResourceOperand,
            Analyzed = analyzed
        };

    public override PlanOperationInfo VisitQueryClause(QueryClauseOperationInfo node, AnalyzedNodeInfo analyzed)
        => new QueryClauseOperationInfo(node.OperationKind, default, default) { Analyzed = analyzed };

    public override PlanOperationInfo VisitResultCall(ResultCallOperationInfo node, AnalyzedNodeInfo analyzed)
        => new ResultCallOperationInfo(default, node.ResultType, node.ItemType, null, default) { Analyzed = analyzed };

    public override PlanOperationInfo VisitRecovery(RecoveryOperationInfo node, AnalyzedNodeInfo analyzed)
        => new RecoveryOperationInfo(default, default, ("", default))
        {
            HandlerOperand = node.HandlerOperand,
            Analyzed = analyzed
        };

    public override PlanOperationInfo VisitSequence(SequenceOperationInfo node, AnalyzedNodeInfo analyzed)
        => new SequenceOperationInfo(default) { Analyzed = analyzed };

    public override PlanOperationInfo VisitUnknown(UnknownOperationInfo node, AnalyzedNodeInfo analyzed)
        => new UnknownOperationInfo(default, "", default) { Analyzed = analyzed };

    public override PlanOperationInfo VisitUsing(UsingOperationInfo node, AnalyzedNodeInfo analyzed)
        => new UsingOperationInfo(default, default, "") { Analyzed = analyzed };

    public override PlanOperationInfo VisitValidate(ValidateOperationInfo node, AnalyzedNodeInfo analyzed)
        // The error is Foam.ValidationFailed for every Validate, so keeping it never generates a step again.
        => new ValidateOperationInfo(default, default, null, node.Error) { Analyzed = analyzed };

    public override PlanOperationInfo VisitVariable(VariableOperationInfo node, AnalyzedNodeInfo analyzed)
        => new VariableOperationInfo(default, null) { Analyzed = analyzed };

    public override PlanOperationInfo VisitWhen(WhenOperationInfo node, AnalyzedNodeInfo analyzed)
        => new WhenOperationInfo(default, default) { ConditionOperand = node.ConditionOperand, Analyzed = analyzed };

    public override PlanOperationInfo VisitIfNull(IfNullOperationInfo node, AnalyzedNodeInfo analyzed)
        => new IfNullOperationInfo(default, default) { Analyzed = analyzed };

    public override PlanOperationInfo VisitWhenAll(WhenAllOperationInfo node, AnalyzedNodeInfo analyzed)
        => new WhenAllOperationInfo(default, default, null) { Analyzed = analyzed };

    public static PlanOperationInfo Build(PlanOperationInfo root) => Build(root, "0");

    private static PlanOperationInfo Build(PlanOperationInfo node, string address)
    {
        var children = node.FlowChildren.Count == 0 ? [] : new PlanOperationInfo[node.FlowChildren.Count];
        for (var i = 0; i < children.Length; i++)
        {
            children[i] = Build(node.FlowChildren[i], address + "." + i.ToString(CultureInfo.InvariantCulture));
        }

        return node.Accept(s_instance, new(node, address, new(children)));
    }
}
