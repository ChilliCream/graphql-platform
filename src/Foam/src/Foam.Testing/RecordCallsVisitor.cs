using System.Diagnostics;

namespace Foam.Testing;

internal sealed class RecordCallsVisitor(CallLog log) : PlanVisitor
{
    protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        if (node.Plan is not null)
        {
            var rewritten = (CallNode<TRoot, TStep, TResult>)base.VisitCall(node);
            return rewritten.Update(Create, node.ParametersRead);
        }

        return PlanNode.CallAsync<TRoot, TStep, TResult>(
            Create,
            node.ParametersRead,
            node.Contract,
            node.DeclaredErrors,
            node.Location,
            node.CallNumber,
            node.IsSynchronous);

        [StackTraceHidden]
        TStep Create(ref TRoot root, Scope scope)
        {
            var step = node.Create(ref root, scope);
            log.Add(step);
            return step;
        }
    }
}
