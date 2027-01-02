using System.Collections.Immutable;

namespace Foam;

internal sealed class UnboundReadsVisitor : PlanVisitor
{
    private readonly Dictionary<PlanNode, ImmutableArray<UnboundRead>> _visited = [with(
        ReferenceEqualityComparer.Instance)];
    private readonly List<Input> _inputs = [];
    private readonly Stack<Frame> _pending = new();
    private ParameterNode? _boundParameter;

    internal bool HasPrivateCalls { get; private set; }

    internal ImmutableArray<UnboundRead> GetReads(PlanNode node)
    {
        if (_visited.TryGetValue(node, out var reads))
        {
            return reads;
        }

        _pending.Push(new(node));
        while (_pending.TryPop(out var frame))
        {
            if (frame.Start >= 0)
            {
                Complete(frame);
            }
            else if (!_visited.ContainsKey(frame.Node))
            {
                Expand(frame.Node);
            }
        }

        return _visited[node];
    }

    private void Expand(PlanNode node)
    {
        // The base visitor enumerates just this node's children. The explicit stack keeps
        // deep plans off the call stack; concrete links cannot form a cycle.
        var start = _inputs.Count;
        _boundParameter = null;
        node.Accept(this);
        _pending.Push(new(node, start, _boundParameter));
        for (var i = _inputs.Count - 1; i >= start; i--)
        {
            var input = _inputs[i];
            if (input.Parameters.IsDefault && !_visited.ContainsKey(input.Node))
            {
                _pending.Push(new(input.Node));
            }
        }
    }

    private void Complete(Frame frame)
    {
        ImmutableArray<UnboundRead> reads = [];
        for (var i = frame.Start; i < _inputs.Count; i++)
        {
            var input = _inputs[i];
            reads = MergeReads(reads, input.Parameters.IsDefault ? _visited[input.Node] : ReadVariables(input));
        }

        _inputs.RemoveRange(frame.Start, _inputs.Count - frame.Start);
        if (frame.BoundParameter is { } parameter && !reads.IsEmpty)
        {
            reads = reads.RemoveAll(read => ReferenceEquals(read.Variable, parameter));
        }

        // Cache the subtree's reads independently of the lambdas that enclose it.
        _visited.Add(frame.Node, reads);
    }

    public override PlanNode Visit(PlanNode node)
    {
        _inputs.Add(new(node));
        return node;
    }

    protected internal override PlanNode VisitLambda<TRoot, TArgument, TResult>(
        LambdaNode<TRoot, TArgument, TResult> node)
    {
        _boundParameter = node.Parameter;
        return base.VisitLambda(node);
    }

    protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        AddReads(node, node.ParametersRead);
        HasPrivateCalls |= node.IsPrivateComposition;
        // Reading Plan would resolve a shared or recursive link.
        if (node is CompositionCallNode<TRoot, TStep, TResult> { RewrittenPlan: { } callee })
        {
            Visit(callee);
        }

        return node;
    }

    protected internal override PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
    {
        if (node.Expression is null)
        {
            AddReads(node, node.ParametersRead);
        }

        return base.VisitOk(node);
    }

    protected internal override PlanNode VisitFail<TRoot, TResult>(FailNode<TRoot, TResult> node)
    {
        AddReads(node, node.ParametersRead);
        return node;
    }

    protected internal override PlanNode VisitProvide<TRoot, TResource, TResult>(
        ProvideNode<TRoot, TResource, TResult> node)
    {
        base.VisitProvide(node);
        AddReads(node, node.ParametersRead);
        return node;
    }

    private void AddReads(PlanNode reader, ImmutableArray<ParameterNode> parameters)
    {
        if (!parameters.IsEmpty)
        {
            _inputs.Add(new(reader, parameters));
        }
    }

    private static ImmutableArray<UnboundRead> ReadVariables(Input input)
    {
        var reads = ImmutableArray.CreateBuilder<UnboundRead>(input.Parameters.Length);
        foreach (var parameter in input.Parameters)
        {
            reads.Add(new(parameter, input.Node));
        }

        return reads.MoveToImmutable();
    }

    private static ImmutableArray<UnboundRead> MergeReads(
        ImmutableArray<UnboundRead> first,
        ImmutableArray<UnboundRead> second)
    {
        if (first.IsEmpty)
        {
            return second;
        }

        if (second.IsEmpty || first == second)
        {
            return first;
        }

        // Keep each reader once without changing the order of the diagnostic.
        var seen = new HashSet<UnboundRead>(first);
        foreach (var read in second)
        {
            if (seen.Add(read))
            {
                first = first.Add(read);
            }
        }

        return first;
    }

    private readonly record struct Frame(PlanNode Node, int Start = -1, ParameterNode? BoundParameter = null);

    private readonly record struct Input(PlanNode Node, ImmutableArray<ParameterNode> Parameters = default);
}
