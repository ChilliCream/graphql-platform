using Foam.Analyzers.Models;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering : PlanOperationVisitor<LowerSite, LoweredNode?>
{
    public override LoweredNode? VisitCall(CallOperationInfo node, LowerSite site) => LiftCall(node, site);

    public override LoweredNode? VisitHandwrittenCall(HandwrittenCallOperationInfo node, LowerSite site)
        => LiftCall(node, site);

    public override LoweredNode? VisitVariable(VariableOperationInfo node, LowerSite site) => LiftCall(node, site);

    public override LoweredNode? VisitResultCall(ResultCallOperationInfo node, LowerSite site)
        => PrepareResultCall(node, new(site.Type, site.Scope, PrepareContinuation.Identity(site.Type)));

    public override LoweredNode? VisitProjection(ProjectionOperationInfo node, LowerSite site)
    {
        if (node.FlowKind != Ok)
        {
            return null;
        }

        var (type, scope) = site;
        return node.ExpressionOperands switch
        {
            { IsInvocation: true, Arguments.Count: 0 } => Add(new UnitNode(IsLocated: true, node.MappedLocation)),
            { IsInvocation: true, Arguments: { Count: 1 } arguments } => AddScalar(
                type,
                Function(new("Ok", type, type), scope, arguments[0], OkBoundary(type, arguments[0])),
                node.MappedLocation),
            _ => null
        };
    }

    public override LoweredNode? VisitFailureRead(FailureReadOperationInfo node, LowerSite site)
    {
        var (type, scope) = site;
        return
            scope.LastOrDefault(slot => slot.Type == FailureType && slot.Name.TrimStart('@') == node.FlowName)
                is { } failureSlot
            ? AddFailure(type, Compute(Read(failureSlot), failureSlot), node.MappedLocation)
            : null;
    }

    public override LoweredNode? VisitFail(FailOperationInfo node, LowerSite site)
    {
        var (type, scope) = site;
        return node.ExpressionOperands is { IsInvocation: true } operands
            ? AddFailure(
                type,
                FailureFunction(node, "Fail", node.OperationType ?? type, scope, operands.Expression),
                node.MappedLocation)
            : null;
    }

    public override LoweredNode? VisitChoice(ChoiceOperationInfo node, LowerSite site)
    {
        var (type, scope) = site;
        if (node.ConditionalOperands is { } conditional)
        {
            return Branch(node, type, scope, conditional);
        }

        return node.SwitchOperands is { } match
            ? WriteSwitch(node, type, scope, match, PrepareContinuation.Identity(type))
            : null;
    }

    public override LoweredNode? VisitContinuation(ContinuationOperationInfo node, LowerSite site)
        => node.FlowKind is Bind or Do && node.FlowChildren.Count == 2 ? PrepareChild(node, site) : null;

    public override LoweredNode? VisitRecovery(RecoveryOperationInfo node, LowerSite site)
        => node.FlowKind == Fallback && node.FlowChildren.Count == 2 ? PrepareChild(node, site) : null;

    public override LoweredNode? VisitFinally(FinallyOperationInfo node, LowerSite site)
        => node.FlowKind == Finally && node.FlowChildren.Count == 2 ? PrepareChild(node, site) : null;

    public override LoweredNode? VisitSequence(SequenceOperationInfo node, LowerSite site)
        => node.Form == PlanForm.Query ? Query(node, site.Type, site.Scope) : null;

    public override LoweredNode? VisitWhenAll(WhenAllOperationInfo node, LowerSite site)
        => WriteWhenAll(node, site.Type, site.Scope);

    public override LoweredNode? VisitValidate(ValidateOperationInfo node, LowerSite site)
        => WriteValidate(node, site.Type, site.Scope);

    public override LoweredNode? VisitForEach(ForEachOperationInfo node, LowerSite site)
        => node.CopiedOperand is { } items ? WriteForEach(node, site.Type, site.Scope, items) : null;

    public override LoweredNode? VisitUsing(UsingOperationInfo node, LowerSite site)
        => node.FlowChildren.Count is 2 or 3 ? WriteUsing(node, site.Type, site.Scope) : null;

    public override LoweredNode? VisitProvide(ProvideOperationInfo node, LowerSite site)
        => node.CopiedOperand is { } resource
            ? WriteProvide(node, site.Type, site.Scope, resource, PrepareContinuation.Identity(site.Type))
            : null;

    public override LoweredNode? VisitWhen(WhenOperationInfo node, LowerSite site)
        => node.CopiedOperand is { } condition
            ? WriteWhen(node, site.Type, site.Scope, condition, PrepareContinuation.Identity(site.Type))
            : null;

    public override LoweredNode? VisitIfNull(IfNullOperationInfo node, LowerSite site) => PrepareChild(node, site);

    public override LoweredNode? VisitQueryClause(QueryClauseOperationInfo node, LowerSite site) => null;

    public override LoweredNode? VisitUnknown(UnknownOperationInfo node, LowerSite site) => null;

    public override LoweredNode? VisitFlow(FlowOperationInfo node, LowerSite site) => null;

    // A call, a variable and a wrapper are all lowered from the call that was authored.
    private LoweredNode? LiftCall(PlanOperationInfo node, LowerSite site)
    {
        var (type, scope) = site;
        var operands = node.ExpressionOperands;
        return node.FlowKind switch
        {
            Call when (node.Call is not null || node.Form == PlanForm.Handwritten) && operands is not null => WriteCall(
                node,
                type,
                scope,
                operands.Expression),
            Variable when operands is not null => WriteCall(node, type, scope, operands.Expression),
            Wrapper when operands is not null => WriteWrapper(node, type, scope, operands),
            _ => null
        };
    }

    private LoweredNode? PrepareChild(PlanOperationInfo node, LowerSite site)
        => Prepare(node, site.Type, site.Scope, PrepareContinuation.Identity(site.Type));
}
