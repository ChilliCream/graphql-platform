namespace Foam.Analyzers.Models;

/// <summary>
/// Dispatches on the record of an operation. A stage that handles every operation overrides every method, so an
/// operation that a stage forgets does not compile.
/// </summary>
internal abstract class PlanOperationVisitor<TArg, TResult>
{
    public abstract TResult VisitCall(CallOperationInfo node, TArg argument);

    public abstract TResult VisitChoice(ChoiceOperationInfo node, TArg argument);

    public abstract TResult VisitContinuation(ContinuationOperationInfo node, TArg argument);

    public abstract TResult VisitFail(FailOperationInfo node, TArg argument);

    public abstract TResult VisitFailureRead(FailureReadOperationInfo node, TArg argument);

    public abstract TResult VisitFinally(FinallyOperationInfo node, TArg argument);

    public abstract TResult VisitForEach(ForEachOperationInfo node, TArg argument);

    public abstract TResult VisitHandwrittenCall(HandwrittenCallOperationInfo node, TArg argument);

    public abstract TResult VisitProjection(ProjectionOperationInfo node, TArg argument);

    public abstract TResult VisitProvide(ProvideOperationInfo node, TArg argument);

    public abstract TResult VisitQueryClause(QueryClauseOperationInfo node, TArg argument);

    public abstract TResult VisitRecovery(RecoveryOperationInfo node, TArg argument);

    public abstract TResult VisitResultCall(ResultCallOperationInfo node, TArg argument);

    public abstract TResult VisitSequence(SequenceOperationInfo node, TArg argument);

    public abstract TResult VisitUnknown(UnknownOperationInfo node, TArg argument);

    public abstract TResult VisitUsing(UsingOperationInfo node, TArg argument);

    public abstract TResult VisitValidate(ValidateOperationInfo node, TArg argument);

    public abstract TResult VisitVariable(VariableOperationInfo node, TArg argument);

    public abstract TResult VisitWhenAll(WhenAllOperationInfo node, TArg argument);

    public abstract TResult VisitWhen(WhenOperationInfo node, TArg argument);

    public abstract TResult VisitIfNull(IfNullOperationInfo node, TArg argument);

    public abstract TResult VisitFlow(FlowOperationInfo node, TArg argument);
}
