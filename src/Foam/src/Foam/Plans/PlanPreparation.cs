using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Foam;

// Prepares the plans of one runtime for its listeners. A plan that reaches a selected call is rewritten to walk
// to it, and every other plan keeps its own root. Everything is cached weakly by the original root, so a plan
// built at run time is collected together with what was prepared for it.
internal sealed class PlanPreparation(ImmutableArray<StepListener> listeners)
{
    // Guards the preparation, so CanHandle is never called concurrently. Readers of prepared plans take no lock.
    private readonly Lock _gate = new();
    private readonly ConditionalWeakTable<PlanNode, PlanNode> _bodies = [];
    private readonly ConditionalWeakTable<
        PlanNode,
        ConcurrentDictionary<(Type, SourceLocation?), PlanNode?>
    > _entries = [];
    private readonly ConditionalWeakTable<PlanNode, Dictionary<int, Prepared>> _plans = [];
    private readonly ConditionalWeakTable<PlanNode, Selection> _selections = [];

    // The plan of a step as a call with a known step type runs it, without an observation of the step itself.
    public PlanNode<TRoot, TResult> GetBody<TRoot, TResult>(PlanNode<TRoot, TResult> root)
    {
        if (!_bodies.TryGetValue(root, out var body))
        {
            lock (_gate)
            {
                if (!_bodies.TryGetValue(root, out body))
                {
                    body = Rewrite(Find(root, childInput: -1) ?? new Scan(this).Run(root));
                    _bodies.Add(root, body);
                }
            }
        }

        return (PlanNode<TRoot, TResult>)body;
    }

    // The observation of a step whose caller's plan does not know its type, or null when no listener selects it.
    // The location is the call, or null for a step input and a step that the application runs. A plan that nothing
    // rewrote is observed around stepEntry, when it has one, as that is how it runs without listeners.
    public ObserveNode<TRoot, TResult>? GetEntry<TRoot, TResult>(
        PlanNode<TRoot, TResult> root,
        Type stepType,
        SourceLocation? location,
        bool isSynchronous,
        PlanNode<TRoot, TResult>? stepEntry)
    {
        var entries = _entries.GetValue(root, static _ => new());
        if (!entries.TryGetValue((stepType, location), out var entry))
        {
            lock (_gate)
            {
                if (!entries.TryGetValue((stepType, location), out entry))
                {
                    var selection = Select(stepType, location, isSynchronous);
                    if (selection.Listeners.IsEmpty)
                    {
                        entry = null;
                    }
                    else
                    {
                        var body = GetBody(root);
                        entry =
                            stepEntry is not null && ReferenceEquals(body, root)
                                ? Observe(stepEntry, selection, runsPlan: false)
                                : Observe(body, selection, runsPlan: true);
                    }

                    entries[(stepType, location)] = entry;
                }
            }
        }

        return (ObserveNode<TRoot, TResult>?)entry;
    }

    private Prepared? Find(PlanNode root, int childInput)
        => _plans.TryGetValue(root, out var variants) && variants.TryGetValue(childInput, out var plan) ? plan : null;

    private Selection Select(Type stepType, SourceLocation? location, bool isSynchronous)
    {
        var step = new StepInfo(stepType, location, isSynchronous);
        ImmutableArray<StepListener> selected = typeof(IUnobservedStep).IsAssignableFrom(stepType)
            ? []
            : [.. listeners.Where(listener => listener.CanHandle(step))];
        return new(step, selected);
    }

    private PlanNode Rewrite(Prepared plan)
        => plan.Body ??= plan.IsAffected ? new Rewriter(this, plan).Visit(plan.Root) : plan.Root;

    // The first listener is outermost: it starts first and ends last.
    private static PlanNode<TRoot, TResult> Observe<TRoot, TResult>(
        PlanNode<TRoot, TResult> source,
        Selection selection,
        bool runsPlan)
    {
        for (var i = selection.Listeners.Length - 1; i >= 0; i--)
        {
            source = new ObserveNode<TRoot, TResult>(source, selection.Step, selection.Listeners[i], runsPlan);
            runsPlan = false;
        }

        return source;
    }

    private sealed record Selection(StepInfo Step, ImmutableArray<StepListener> Listeners);

    // A plan is prepared once for each child input whose calls its callers have scanned, -1 for none.
    private sealed class Prepared(PlanNode root, int childInput)
    {
        public PlanNode Root { get; } = root;

        public int ChildInput { get; } = childInput;

        public bool IsAffected { get; set; }

        public PlanNode? Body { get; set; }

        // The links of the scan. They are dropped before the plan is published: a shared callee must not keep
        // the plans that call it alive.
        public List<Prepared> Callers { get; } = [];

        public Dictionary<PlanNode, Prepared> Callees { get; } = new(ReferenceEqualityComparer.Instance);
    }

    // Finds the plans that reach a selected call, over the plan and all linked plans.
    private sealed class Scan(PlanPreparation owner) : PlanVisitor
    {
        private readonly Dictionary<(PlanNode Root, int ChildInput), Prepared> _found = [];
        private readonly Queue<Prepared> _unread = new();
        private readonly Dictionary<ParameterNode, PlanNode> _sources = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<PlanNode> _seen = new(ReferenceEqualityComparer.Instance);
        private Prepared _current = null!;

        public Prepared Run(PlanNode root)
        {
            var result = Add(root, childInput: -1);
            while (_unread.TryDequeue(out var plan))
            {
                _current = plan;
                _sources.Clear();
                _seen.Clear();
                Visit(plan.Root);
            }

            MarkCallers();
            foreach (var plan in _found.Values)
            {
                owner.Rewrite(plan);
            }

            foreach (var plan in _found.Values)
            {
                plan.Callers.Clear();
                plan.Callees.Clear();
                owner._plans.GetValue(plan.Root, static _ => [])[plan.ChildInput] = plan;
            }

            return result;
        }

        public override PlanNode Visit(PlanNode node) => _seen.Add(node) ? node.Accept(this) : node;

        protected internal override PlanNode VisitThen<TRoot, TSource, TResult>(ThenNode<TRoot, TSource, TResult> node)
        {
            _sources[node.Continuation.Parameter] = node.Source;
            return base.VisitThen(node);
        }

        protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        {
            // A leaf's own operation is not a call of another step.
            if (node.AsyncLeafOperation is not null)
            {
                return node;
            }

            if (node.KnownStepType is { } stepType)
            {
                if (!owner._selections.TryGetValue(node, out var selection))
                {
                    selection = owner.Select(stepType, node.Location, node.IsSynchronous);
                    owner._selections.Add(node, selection);
                }

                _current.IsAffected |= !selection.Listeners.IsEmpty;
            }
            else
            {
                // Only the run shows which step this is, unless it is the child whose calls the caller scanned.
                _current.IsAffected |=
                    node.Contract is not { DispatchedChildInput: >= 0 and var input } || input != _current.ChildInput;
            }

            if (node.Plan is { } linked)
            {
                var callee = Add(linked, CoveredInput(node));
                _current.Callees[node] = callee;
                // A plan found by an earlier scan is final. It takes no more callers.
                _current.IsAffected |= callee.IsAffected;
                if (callee.Body is null)
                {
                    callee.Callers.Add(_current);
                }
            }

            return node;
        }

        private Prepared Add(PlanNode root, int childInput)
        {
            if (owner.Find(root, childInput) is { } known)
            {
                return known;
            }

            if (!_found.TryGetValue((root, childInput), out var plan))
            {
                plan = new(root, childInput);
                _found.Add((root, childInput), plan);
                _unread.Enqueue(plan);
            }

            return plan;
        }

        // The child input of the callee whose calls are part of the caller's plan: the caller built the callee
        // with a visible child, or passes such a child of its own on.
        private int CoveredInput<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
            where TStep : IStep<TResult>
        {
            if (node.ForwardedChildInput >= 0)
            {
                return node.ForwardedChildInput == _current.ChildInput ? node.ForwardedChildInput : -1;
            }

            return
                node.ChildArgument is { } child
                && node.ParametersRead is [var read]
                && _sources.TryGetValue(read, out var construction)
                && ReferenceEquals(construction, child.Construction)
                && _sources.TryGetValue(child.Child, out var source)
                && source.NodeType == PlanNodeType.Invoke
                ? child.Index
                : -1;
        }

        private void MarkCallers()
        {
            var affected = new Queue<Prepared>(_found.Values.Where(static plan => plan.IsAffected));
            while (affected.TryDequeue(out var plan))
            {
                foreach (var caller in plan.Callers)
                {
                    if (!caller.IsAffected)
                    {
                        caller.IsAffected = true;
                        affected.Enqueue(caller);
                    }
                }
            }
        }
    }

    // Copies an affected plan with its selected calls observed and its calls to affected plans relinked.
    // No node of the copy keeps a compiled method, which would call its children directly.
    private sealed class Rewriter(PlanPreparation owner, Prepared plan) : PlanVisitor
    {
        private readonly Dictionary<PlanNode, PlanNode> _rewritten = new(ReferenceEqualityComparer.Instance);

        public override PlanNode Visit(PlanNode node)
        {
            if (!_rewritten.TryGetValue(node, out var rewritten))
            {
                rewritten = base.Visit(node).WithoutCompiledMethod();
                _rewritten.Add(node, rewritten);
            }

            return rewritten;
        }

        protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        {
            PlanNode<TRoot, TResult> call =
                plan.Callees.TryGetValue(node, out var callee) && callee.IsAffected ? Relink(node, callee) : node;
            // Visit strips the node that replaces this one, so the call inside an observation is stripped here.
            return owner._selections.TryGetValue(node, out var selection)
                ? Observe((PlanNode<TRoot, TResult>)call.WithoutCompiledMethod(), selection, runsPlan: false)
                : call;
        }

        private CallNode<TRoot, TStep, TResult> Relink<TRoot, TStep, TResult>(
            CallNode<TRoot, TStep, TResult> node,
            Prepared callee)
            where TStep : IStep<TResult>
        {
            // A concrete callee reads the caller's variables, so it stays a plan in the caller's scope.
            if (node is CompositionCallNode<TRoot, TStep, TResult> { HasSharedPlan: false })
            {
                return node.Update((PlanNode<TStep, TResult>)owner.Rewrite(callee));
            }

            // A shared callee can call back into this plan, so its body is read when the call runs.
            return node is RecursiveCallNode<TRoot, TStep, TResult>
                ? new RecursiveCallNode<TRoot, TStep, TResult>(
                    node.Create,
                    Body,
                    node.ParametersRead,
                    node.Contract,
                    node.DeclaredErrors,
                    node.Location)
                : new CompositionCallNode<TRoot, TStep, TResult>(
                    node.Create,
                    Body,
                    node.ParametersRead,
                    node.Contract,
                    node.DeclaredErrors,
                    node.Location);

            PlanNode<TStep, TResult> Body() => (PlanNode<TStep, TResult>)callee.Body!;
        }
    }
}
