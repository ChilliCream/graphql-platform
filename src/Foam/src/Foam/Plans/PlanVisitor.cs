using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Foam;

/// <summary>
/// Rewrites a plan, retaining unchanged nodes by reference.
/// </summary>
public abstract partial class PlanVisitor
{
    private const int ShallowPathLimit = 16;
    private List<VisitFrame>? _active;
    private HashSet<PlanNode>? _deepStructural;
    private Dictionary<PlanNode, ActiveVisit>? _deepActive;
    private PlanNode? _linkRoot;
    private int _linkDepth;
    private Dictionary<PlanNode, PlanNode?>? _recursiveTargets;
    private UnboundReadsVisitor? _recursiveReads;
    private int _pendingTargets;

    /// <summary>
    /// Visits a node and returns the original node or its replacement.
    /// </summary>
    public virtual PlanNode Visit(PlanNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return _linkRoot is null ? VisitRoot(node, dispatchOverride: false) : VisitNode(node);
    }

    private PlanNode VisitNode(PlanNode node)
    {
        var active = _active ??= [];
        if (active.Count == ShallowPathLimit)
        {
            return _linkDepth == 0 ? VisitDeepStructural(node, active) : VisitDeepNode(node, active);
        }

        var path = CollectionsMarshal.AsSpan(active);
        for (var i = path.Length - 1; i >= 0 && path[i].Depth == _linkDepth; i--)
        {
            if (ReferenceEquals(path[i].Node, node))
            {
                // A visitor override can traverse a link without using VisitLinkedPlan.
                return node;
            }
        }

        active.Add(new(node, _linkDepth, ReferenceEquals(node, _linkRoot)));
        try
        {
            return ValidateResult(node, node.Accept(this));
        }
        finally
        {
            active.RemoveAt(active.Count - 1);
        }
    }

    // Most plans need only a short path. Index longer paths to keep large rewrites linear.
    private PlanNode VisitDeepStructural(PlanNode node, List<VisitFrame> shallow)
    {
        var active = _deepStructural ??= new(ReferenceEqualityComparer.Instance);
        var first = active.Count == 0;
        if (first)
        {
            foreach (var frame in shallow)
            {
                active.Add(frame.Node);
            }
        }

        if (!active.Add(node))
        {
            if (first)
            {
                active.Clear();
            }

            return node;
        }

        try
        {
            return ValidateResult(node, node.Accept(this));
        }
        finally
        {
            if (first)
            {
                active.Clear();
            }
            else
            {
                active.Remove(node);
            }
        }
    }

    private PlanNode VisitDeepNode(PlanNode node, List<VisitFrame> shallow)
    {
        var active = _deepActive ??= new(ReferenceEqualityComparer.Instance);
        var first = active.Count == 0;
        if (first)
        {
            foreach (var frame in shallow)
            {
                var linked = frame.IsLinkRoot || (active.TryGetValue(frame.Node, out var prior) && prior.IsLinkRoot);
                active[frame.Node] = new(frame.Depth, linked);
            }
        }

        var hadEntry = active.TryGetValue(node, out var previous);
        if (hadEntry && previous.Depth == _linkDepth)
        {
            if (first)
            {
                active.Clear();
            }

            return node;
        }

        active[node] = new(_linkDepth, previous.IsLinkRoot || ReferenceEquals(node, _linkRoot));
        try
        {
            return ValidateResult(node, node.Accept(this));
        }
        finally
        {
            if (first)
            {
                active.Clear();
            }
            else if (hadEntry)
            {
                active[node] = previous;
            }
            else
            {
                active.Remove(node);
            }
        }
    }

    private PlanNode VisitRoot(PlanNode node, bool dispatchOverride)
    {
        _linkRoot = node;
        try
        {
            var replacement = ValidateResult(node, dispatchOverride ? Visit(node) : VisitNode(node));
            return CompleteLink(node, replacement, isRoot: true);
        }
        finally
        {
            _linkRoot = null;
            _recursiveTargets = null;
            _recursiveReads = null;
            _pendingTargets = 0;
        }
    }

    /// <summary>
    /// Visits a node and verifies that the replacement has the expected type.
    /// </summary>
    public TNode VisitAndConvert<TNode>(TNode node) where TNode : PlanNode
    {
        ArgumentNullException.ThrowIfNull(node);

        // An override of Visit can return a node without calling the base implementation.
        var replacement = _linkRoot is null
            ? VisitRoot(node, dispatchOverride: true)
            : ValidateResult(node, Visit(node));
        return replacement is TNode compatible
            ? compatible
            : throw ThrowHelper.IncompatibleVisitorNode(node, typeof(TNode), replacement);
    }

    private static PlanNode ValidateResult(PlanNode node, PlanNode? replacement)
        => replacement is not null && (ReferenceEquals(node, replacement) || node.Type == replacement.Type)
            ? replacement
            : throw ThrowHelper.IncompatibleVisitorResult(node, replacement);

    /// <summary>
    /// Visits the call node and returns its replacement.
    /// </summary>
    /// <remarks>
    /// An override that follows the callee with <see cref="VisitAndConvert{TNode}"/> rewrites only
    /// the first level of a recursive plan. Use <see cref="VisitLinkedPlan{TStep, TResult}"/> instead.
    /// </remarks>
    protected internal virtual PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        where TStep : IStep<TResult>
    {
        if (node.Plan is not { } plan)
        {
            return node;
        }

        var rewritten = VisitLinkedPlan(plan);
        if (node is not RecursiveCallNode<TRoot, TStep, TResult>
            || ReferenceEquals(plan, rewritten))
        {
            return node.Update(rewritten);
        }

        if ((_recursiveReads ??= new()).GetReads(rewritten) is { IsEmpty: false } reads)
        {
            throw ThrowHelper.UnboundRecursiveVariables(rewritten, reads);
        }

        return new RecursiveCallNode<TRoot, TStep, TResult>(
            node.Create,
            () => rewritten,
            node.ParametersRead,
            node.Contract,
            node.DeclaredErrors,
            node.Location)
        {
            ChildArgument = node.ChildArgument,
            ForwardedChildInput = node.ForwardedChildInput,
            CallNumber = node.CallNumber
        };
    }

    /// <summary>
    /// Visits a call's linked plan and tracks recursive links for the rewrite.
    /// </summary>
    /// <remarks>
    /// Use this method when an override follows a call's plan. Following it with
    /// <see cref="VisitAndConvert{TNode}"/> rewrites only the first level of a recursive plan.
    /// </remarks>
    protected PlanNode<TStep, TResult> VisitLinkedPlan<TStep, TResult>(PlanNode<TStep, TResult> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (_linkRoot is not { } root)
        {
            return VisitAndConvert(plan);
        }

        // A structural subtree may be shared by different callees. It is not a back edge
        // unless the callee itself is already on the current call path.
        if (ReferenceEquals(plan, root) || IsActiveLink(plan))
        {
            var targets = _recursiveTargets ??= new(ReferenceEqualityComparer.Instance);
            if (targets.TryAdd(plan, null))
            {
                _pendingTargets++;
            }

            return plan;
        }

        _linkRoot = plan;
        _linkDepth++;
        try
        {
            return (PlanNode<TStep, TResult>)CompleteLink(plan, VisitAndConvert(plan));
        }
        finally
        {
            _linkDepth--;
            _linkRoot = root;
        }
    }

    private bool IsActiveLink(PlanNode plan)
    {
        if (_deepActive is { Count: > 0 } active)
        {
            return active.TryGetValue(plan, out var visit) && visit.IsLinkRoot;
        }

        foreach (ref readonly var frame in CollectionsMarshal.AsSpan(_active))
        {
            if (frame.IsLinkRoot && ReferenceEquals(frame.Node, plan))
            {
                return true;
            }
        }

        return false;
    }

    private readonly record struct VisitFrame(PlanNode Node, int Depth, bool IsLinkRoot);

    private readonly record struct ActiveVisit(int Depth, bool IsLinkRoot);

    private PlanNode CompleteLink(PlanNode plan, PlanNode replacement, bool isRoot = false)
    {
        if (_recursiveTargets is not { } targets
            || !targets.TryGetValue(plan, out var result)
            || result is not null)
        {
            return replacement;
        }

        targets[plan] = replacement;
        if (--_pendingTargets != 0)
        {
            return replacement;
        }

        _recursiveTargets = null;
        return ReferenceEquals(plan, replacement)
            ? plan
            : new RecursiveRelinker(targets, _recursiveReads ??= new()).Relink(replacement, isRoot);
    }

    // Prepared plans never leave the runtime, so no visitor meets an observation.
    internal virtual PlanNode VisitObserve<TRoot, TResult>(ObserveNode<TRoot, TResult> node)
        => throw new System.Diagnostics.UnreachableException();

    /// <summary>
    /// Visits the invoke node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitInvoke<TRoot, TResult>(InvokeNode<TRoot, TResult> node)
        => node.Update(VisitAndConvert(node.Child));

    /// <summary>
    /// Visits the then node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitThen<TRoot, TSource, TResult>(ThenNode<TRoot, TSource, TResult> node)
        => node.Update(VisitAndConvert(node.Source), VisitAndConvert(node.Continuation));

    /// <summary>
    /// Visits the do node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitDo<TRoot, TSource, TAction>(DoNode<TRoot, TSource, TAction> node)
        => node.Update(VisitAndConvert(node.Source), VisitAndConvert(node.Action));

    /// <summary>
    /// Visits the map node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitMap<TRoot, TSource, TResult>(MapNode<TRoot, TSource, TResult> node)
        => node.Update(VisitAndConvert(node.Source), VisitAndConvert(node.Selector));

    /// <summary>
    /// Visits the or-else node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitOrElse<TRoot, TResult>(OrElseNode<TRoot, TResult> node)
        => node.Update(VisitAndConvert(node.Source), VisitAndConvert(node.Handler));

    /// <summary>
    /// Visits the ok node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
        => node.Expression is { } expression ? node.Update(VisitAndConvert(expression)) : node;

    /// <summary>
    /// Visits the fail node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitFail<TRoot, TResult>(FailNode<TRoot, TResult> node) => node;

    /// <summary>
    /// Visits the finally node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitFinally<TRoot, TResult>(FinallyNode<TRoot, TResult> node)
        => node.Update(VisitAndConvert(node.Body), VisitAndConvert(node.Cleanup));

    /// <summary>
    /// Visits the for-each node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitForEach<TRoot, TItem, TResult>(ForEachNode<TRoot, TItem, TResult> node)
        => node.Update(VisitAndConvert(node.Source), VisitAndConvert(node.Body));

    /// <summary>
    /// Visits the parallel for-each node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitParallelForEach<TRoot, TItem, TResult>(
        ParallelForEachNode<TRoot, TItem, TResult> node)
        => node.Update(
            source: VisitAndConvert(node.Source),
            maxDegreeOfParallelism: VisitAndConvert(node.MaxDegreeOfParallelism),
            body: VisitAndConvert(node.Body));

    /// <summary>Visits the 2-branch WhenAll node and returns its replacement.</summary>
    protected internal virtual PlanNode VisitWhenAll<TRoot, TFirst, TSecond>(WhenAllNode<TRoot, TFirst, TSecond> node)
        => node.Update(VisitAndConvert(node.First), VisitAndConvert(node.Second));

    /// <summary>Visits the 3-branch WhenAll node and returns its replacement.</summary>
    protected internal virtual PlanNode VisitWhenAll<TRoot, TFirst, TSecond, TThird>(
        WhenAllNode<TRoot, TFirst, TSecond, TThird> node)
        => node.Update(VisitAndConvert(node.First), VisitAndConvert(node.Second), VisitAndConvert(node.Third));

    /// <summary>Visits the 4-branch WhenAll node and returns its replacement.</summary>
    protected internal virtual PlanNode VisitWhenAll<TRoot, TFirst, TSecond, TThird, TFourth>(
        WhenAllNode<TRoot, TFirst, TSecond, TThird, TFourth> node)
        => node.Update(
            VisitAndConvert(node.First),
            VisitAndConvert(node.Second),
            VisitAndConvert(node.Third),
            VisitAndConvert(node.Fourth));

    /// <summary>
    /// Visits the using node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitUsing<TRoot, TResource, TResult>(UsingNode<TRoot, TResource, TResult> node)
        => node.Update(VisitAndConvert(node.Acquire), VisitAndConvert(node.Body), VisitAndConvert(node.Release));

    /// <summary>
    /// Visits the provide node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitProvide<TRoot, TResource, TResult>(
        ProvideNode<TRoot, TResource, TResult> node)
        where TResource : notnull
        => node.Update(VisitAndConvert(node.Resource), VisitAndConvert(node.Body));

    /// <summary>
    /// Visits the parameter node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitParameter(ParameterNode node) => node;

    /// <summary>
    /// Visits the conditional node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitConditional<TRoot, TResult>(ConditionalNode<TRoot, TResult> node)
        => node.Update(VisitAndConvert(node.Test), VisitAndConvert(node.IfTrue), VisitAndConvert(node.IfFalse));

    /// <summary>
    /// Visits the switch node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitSwitch<TRoot, TTest, TResult>(SwitchNode<TRoot, TTest, TResult> node)
        => node.Update(
            VisitAndConvert(node.Value),
            VisitItems(node.Cases, VisitCase),
            VisitAndConvert(node.DefaultBody));

    /// <summary>
    /// Visits the lambda node and returns its replacement. If the variable changes, the body must read the replacement variable.
    /// </summary>
    protected internal virtual PlanNode VisitLambda<TRoot, TArgument, TResult>(
        LambdaNode<TRoot, TArgument, TResult> node)
        => node.Update(VisitAndConvert(node.Parameter), VisitAndConvert(node.Body));

    /// <summary>
    /// Visits the case node and returns its replacement.
    /// </summary>
    protected internal virtual SwitchCase<TRoot, TTest, TResult> VisitCase<TRoot, TTest, TResult>(
        SwitchCase<TRoot, TTest, TResult> @case)
        => @case.Update(VisitAndConvert(@case.Body));

    /// <summary>
    /// Visits the Validate node and returns its replacement.
    /// </summary>
    protected internal virtual PlanNode VisitValidate<TRoot, TValues>(ValidateNode<TRoot, TValues> node)
        => node.Update(VisitItems(node.Branches, branch => branch.Accept(this)));

    /// <summary>
    /// Visits a Validate branch and returns its replacement.
    /// </summary>
    protected internal virtual ValidateBranch<TRoot, TValues> VisitValidateBranch<TRoot, TValues, T>(
        ValidateBranch<TRoot, TValues, T> branch)
        => branch.Update(VisitAndConvert(branch.Body));

    private static ImmutableArray<TItem> VisitItems<TItem>(ImmutableArray<TItem> items, Func<TItem, TItem> visit)
        where TItem : class
    {
        ImmutableArray<TItem>.Builder? updated = null;
        for (var i = 0; i < items.Length; i++)
        {
            var item = visit(items[i]);
            if (!ReferenceEquals(item, items[i]))
            {
                updated ??= items.ToBuilder();
                updated[i] = item;
            }
        }

        return updated is null ? items : updated.MoveToImmutable();
    }
}
