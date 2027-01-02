using Foam.Analyzers.Models;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Gives the analyzed tree the shape that lowering reads. Analysis keeps the shape that was authored and records the
/// facts; the rewrites that change the shape are all here.
/// </summary>
/// <remarks>
/// A call that has a child argument becomes a wrapper whose child is that argument. A subtree that no rewrite touches is
/// returned as it is.
/// </remarks>
internal sealed class PlanNormalizer : PlanOperationVisitor<NoArgument, PlanOperationInfo>
{
    private static readonly PlanNormalizer s_instance = new();

    private PlanNormalizer() { }

    public override PlanOperationInfo VisitCall(CallOperationInfo node, NoArgument argument)
    {
        var call = Rebuild(node);
        return call is { FlowKind: Call, FlowChildren.Count: 1 } ? call with { FlowKind = Wrapper } : call;
    }

    public override PlanOperationInfo VisitChoice(ChoiceOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitContinuation(ContinuationOperationInfo node, NoArgument argument)
        => Rebuild(node);

    public override PlanOperationInfo VisitFail(FailOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitFailureRead(FailureReadOperationInfo node, NoArgument argument)
        => Rebuild(node);

    public override PlanOperationInfo VisitFinally(FinallyOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitForEach(ForEachOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitHandwrittenCall(HandwrittenCallOperationInfo node, NoArgument argument)
        => Rebuild(node);

    public override PlanOperationInfo VisitProjection(ProjectionOperationInfo node, NoArgument argument)
        => Rebuild(node);

    public override PlanOperationInfo VisitProvide(ProvideOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitQueryClause(QueryClauseOperationInfo node, NoArgument argument)
        => Rebuild(node);

    public override PlanOperationInfo VisitRecovery(RecoveryOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitResultCall(ResultCallOperationInfo node, NoArgument argument) => node;

    public override PlanOperationInfo VisitSequence(SequenceOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitUnknown(UnknownOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitUsing(UsingOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitValidate(ValidateOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitVariable(VariableOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitWhen(WhenOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitIfNull(IfNullOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitWhenAll(WhenAllOperationInfo node, NoArgument argument) => Rebuild(node);

    public override PlanOperationInfo VisitFlow(FlowOperationInfo node, NoArgument argument) => Rebuild(node);

    private PlanOperationInfo Rebuild(PlanOperationInfo node)
    {
        PlanOperationInfo[]? children = null;
        for (var i = 0; i < node.FlowChildren.Count; i++)
        {
            var child = node.FlowChildren[i];
            var normalized = child.Accept(this, default);
            if (ReferenceEquals(normalized, child))
            {
                continue;
            }

            if (children is null)
            {
                children = new PlanOperationInfo[node.FlowChildren.Count];
                for (var j = 0; j < children.Length; j++)
                {
                    children[j] = node.FlowChildren[j];
                }
            }
            children[i] = normalized;
        }

        return children is null ? node : node with { FlowChildren = new(children) };
    }

    public static PlanOperationInfo Normalize(PlanOperationInfo root) => root.Accept(s_instance, default);
}
