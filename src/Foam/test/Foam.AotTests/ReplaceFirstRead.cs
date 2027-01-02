namespace Foam.AotTests;

internal sealed class ReplaceFirstRead : PlanVisitor
{
    public int Replacements { get; private set; }

    protected override PlanNode VisitCall<TRoot, TStep, TResult>(
        CallNode<TRoot, TStep, TResult> node)
    {
        if (Replacements == 0 && node is CallNode<TRoot, Values.ReadValue, int> read)
        {
            Replacements++;
            return PlanNode.CallAsync<TRoot, Values.ReadValue, int>(
                static (ref _, _) => new(40),
                parametersRead: read.ParametersRead,
                contract: read.Contract,
                declaredErrors: read.DeclaredErrors,
                location: read.Location);
        }

        return base.VisitCall(node);
    }
}
