namespace Foam.Analyzers.Generators;

/// <summary>
/// Tells whether the author wrote every step that a node calls as a synchronous step, as PlanNode.IsSynchronous does at
/// run time.
/// </summary>
internal sealed class SynchronousNodeVisitor : LoweredVisitor<bool>
{
    // By the index of the node: nested scopes ask for the same nodes again.
    private readonly Dictionary<int, bool> _known = [];

    public bool IsSynchronous(LoweredNode node)
    {
        if (!_known.TryGetValue(node.Index, out var synchronous))
        {
            synchronous = node.Accept(this);
            _known.Add(node.Index, synchronous);
        }

        return synchronous;
    }

    public override bool VisitUnit(UnitNode node) => true;

    public override bool VisitValue(ValueNode node) => true;

    public override bool VisitFail(FailNode node) => true;

    public override bool VisitSequence(SequenceNode node) => IsSynchronous(node.First) && IsSynchronous(node.Second);

    public override bool VisitConditional(ConditionalNode node)
        => IsSynchronous(node.Test) && IsSynchronous(node.WhenTrue) && IsSynchronous(node.WhenFalse);

    public override bool VisitSwitch(SwitchNode node) => IsSynchronous(node.Test) && node.Arms.All(IsSynchronous);

    public override bool VisitOrElse(OrElseNode node) => IsSynchronous(node.Source) && IsSynchronous(node.Handler);

    public override bool VisitForEach(ForEachNode node) => IsSynchronous(node.Source) && IsSynchronous(node.Body);

    public override bool VisitParallelForEach(ParallelForEachNode node) => false;

    public override bool VisitFinally(FinallyNode node) => IsSynchronous(node.Body) && IsSynchronous(node.Cleanup);

    // Without a release step the resource is disposed, which may suspend.
    public override bool VisitUsing(UsingNode node)
        => node.Release is { } release
        && IsSynchronous(node.Acquire)
        && IsSynchronous(node.Body)
        && IsSynchronous(release.Body);

    public override bool VisitProvide(ProvideNode node)
        => node.Cancellation is null && IsSynchronous(node.Resource) && IsSynchronous(node.Body);

    public override bool VisitWhenAll(WhenAllNode node) => false;

    public override bool VisitValidate(ValidateNode node) => node.Branches.All(branch => IsSynchronous(branch.Body));

    // The wrapper that gets the child may suspend.
    public override bool VisitInvoke(InvokeNode node) => false;

    public override bool VisitCall(CallNode node)
        => node.Target.IsSynchronous || node is { Target.FactoryMethod: "Call", Call.Call.IsSynchronous: true };

    public override bool VisitCast(CastNode node) => IsSynchronous(node.Source);

    public override bool VisitConverted(ConvertedNode node) => IsSynchronous(node.Source);
}
