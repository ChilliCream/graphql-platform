using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private PrepareVisitor? _preparer;

    private PrepareVisitor Preparer => _preparer ??= new(this);

    private readonly record struct PrepareSite(string Type, IReadOnlyList<Slot> Scope, PrepareContinuation Next);

    // An operation that is not captured on its own is lowered as it is, behind the continuation.
    private sealed class PrepareVisitor(PlanLowering lowering) : PlanOperationVisitor<PrepareSite, LoweredNode?>
    {
        public override LoweredNode? VisitCall(CallOperationInfo node, PrepareSite site)
            => lowering.PrepareCall(node, site);

        public override LoweredNode? VisitHandwrittenCall(HandwrittenCallOperationInfo node, PrepareSite site)
            => lowering.PrepareCall(node, site);

        public override LoweredNode? VisitResultCall(ResultCallOperationInfo node, PrepareSite site)
            => lowering.PrepareResultCall(node, site);

        public override LoweredNode? VisitVariable(VariableOperationInfo node, PrepareSite site)
            => lowering.PrepareCall(node, site);

        public override LoweredNode? VisitProjection(ProjectionOperationInfo node, PrepareSite site)
            => lowering.PrepareOk(node, site);

        public override LoweredNode? VisitFail(FailOperationInfo node, PrepareSite site)
            => lowering.PrepareFail(node, site);

        public override LoweredNode? VisitChoice(ChoiceOperationInfo node, PrepareSite site)
            => lowering.PrepareChoice(node, site);

        public override LoweredNode? VisitProvide(ProvideOperationInfo node, PrepareSite site)
            => lowering.PrepareProvide(node, site);

        public override LoweredNode? VisitWhen(WhenOperationInfo node, PrepareSite site)
            => lowering.PrepareWhen(node, site);

        public override LoweredNode? VisitIfNull(IfNullOperationInfo node, PrepareSite site)
            => lowering.PrepareIfNull(node, site);

        public override LoweredNode? VisitRecovery(RecoveryOperationInfo node, PrepareSite site)
            => lowering.PrepareRecovery(node, site);

        public override LoweredNode? VisitContinuation(ContinuationOperationInfo node, PrepareSite site)
            => lowering.PrepareChain(node, site);

        public override LoweredNode? VisitFinally(FinallyOperationInfo node, PrepareSite site)
            => lowering.PrepareChain(node, site);

        public override LoweredNode? VisitFailureRead(FailureReadOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);

        public override LoweredNode? VisitSequence(SequenceOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);

        public override LoweredNode? VisitQueryClause(QueryClauseOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);

        public override LoweredNode? VisitWhenAll(WhenAllOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);

        public override LoweredNode? VisitValidate(ValidateOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);

        public override LoweredNode? VisitForEach(ForEachOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);

        public override LoweredNode? VisitUsing(UsingOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);

        public override LoweredNode? VisitUnknown(UnknownOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);

        public override LoweredNode? VisitFlow(FlowOperationInfo node, PrepareSite site)
            => lowering.PrepareDefault(node, site);
    }
}
