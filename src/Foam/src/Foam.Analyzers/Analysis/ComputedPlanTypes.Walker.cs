using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

internal partial class ComputedPlanTypes
{
    private Walk? _walker;

    private Walk Walker => _walker ??= new(this);

    private readonly record struct TypeSite(
        IReadOnlyList<Slot> Scope,
        bool NeedsType,
        bool RecoverySource,
        IReadOnlyList<Slot>? WriteScope)
    {
        public bool DiscardsValue { get; init; }
    }

    // An operation that has no type to supply of its own passes on to its children.
    private sealed class Walk(ComputedPlanTypes types) : PlanOperationVisitor<TypeSite, (string? Type, bool IsRebound)>
    {
        public override (string? Type, bool IsRebound) VisitContinuation(ContinuationOperationInfo node, TypeSite site)
            => node.FlowKind is Bind or Do && node.FlowChildren.Count == 2
                ? types.ReadContinuation(node, site)
                : types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitWhenAll(WhenAllOperationInfo node, TypeSite site)
            => types.ReadGroup(node, site);

        public override (string? Type, bool IsRebound) VisitValidate(ValidateOperationInfo node, TypeSite site)
            => types.ReadGroup(node, site);

        public override (string? Type, bool IsRebound) VisitForEach(ForEachOperationInfo node, TypeSite site)
            => node.FlowChildren.Count == 1 && node.LocalNames.Count == 1
                ? types.ReadForEach(node, node.ValueType, site.Scope, site.WriteScope)
                : types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitUsing(UsingOperationInfo node, TypeSite site)
            => node.FlowChildren.Count >= 2 && node.LocalNames.Count == node.FlowChildren.Count - 1
                ? types.ReadUsing(node, site)
                : types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitSequence(SequenceOperationInfo node, TypeSite site)
            => node.Form switch
            {
                PlanForm.Pattern => types.ReadPattern(node, site),
                PlanForm.Query => (
                    types.Query(node, site.Scope, site.NeedsType, site.RecoverySource, site.WriteScope),
                    types.IsCorrected(node)),
                _ => types.VisitChildren(node, site)
            };

        public override (string? Type, bool IsRebound) VisitCall(CallOperationInfo node, TypeSite site)
            => node.FlowKind switch
            {
                Wrapper when node.Call?.Step.Arity > 0 && node.FlowChildren.Count == 1 =>
                    types.ReadWrapper(node, node.FlowChildren[0], site.Scope, site.WriteScope),
                // An operation that passes the value on can hold the type parameter too, so it takes the correction.
                Call when types.InferCall(node) is { } inferred => types.SaveCorrection(node, inferred),
                _ => types.VisitChildren(node, site)
            };

        public override (string? Type, bool IsRebound) VisitRecovery(RecoveryOperationInfo node, TypeSite site)
            => node.FlowKind == Fallback
            && node.Form is PlanForm.OrElse or PlanForm.OrElseStep or PlanForm.WholeMapError
                ? types.ReadRecovery(node, site)
                : types.ReadProtected(node, site);

        public override (string? Type, bool IsRebound) VisitProjection(ProjectionOperationInfo node, TypeSite site)
            => node.FlowKind == Ok && node.Site is { } ok && types.FindSite(ok) is InvocationExpressionSyntax invocation
                ? types.ReadOk(node, invocation, node.ValueType, site.Scope, site.NeedsType)
                : types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitHandwrittenCall(
            HandwrittenCallOperationInfo node,
            TypeSite site)
            => types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitResultCall(ResultCallOperationInfo node, TypeSite site)
            => (node.ItemType, false);

        public override (string? Type, bool IsRebound) VisitVariable(VariableOperationInfo node, TypeSite site)
            => types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitFail(FailOperationInfo node, TypeSite site)
            => types.ReadFail(node, site);

        public override (string? Type, bool IsRebound) VisitFailureRead(FailureReadOperationInfo node, TypeSite site)
            => types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitChoice(ChoiceOperationInfo node, TypeSite site)
            => types.ReadChoice(node, site);

        public override (string? Type, bool IsRebound) VisitProvide(ProvideOperationInfo node, TypeSite site)
            => types.ReadProvide(node, site);

        public override (string? Type, bool IsRebound) VisitFinally(FinallyOperationInfo node, TypeSite site)
            => types.ReadScope(node, site);

        public override (string? Type, bool IsRebound) VisitWhen(WhenOperationInfo node, TypeSite site)
            => types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitIfNull(IfNullOperationInfo node, TypeSite site)
            => types.ReadIfNull(node, site);

        public override (string? Type, bool IsRebound) VisitQueryClause(QueryClauseOperationInfo node, TypeSite site)
            => types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitUnknown(UnknownOperationInfo node, TypeSite site)
            => types.VisitChildren(node, site);

        public override (string? Type, bool IsRebound) VisitFlow(FlowOperationInfo node, TypeSite site)
            => types.VisitChildren(node, site);
    }
}
