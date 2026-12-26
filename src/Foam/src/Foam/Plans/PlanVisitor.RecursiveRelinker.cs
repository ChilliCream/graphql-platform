namespace Foam;

public abstract partial class PlanVisitor
{
    private sealed class RecursiveRelinker(Dictionary<PlanNode, PlanNode?> targets, UnboundReadsVisitor variables)
        : PlanVisitor
    {
        private readonly Dictionary<PlanNode, Entry> _entries = [with(ReferenceEqualityComparer.Instance)];
        private readonly Queue<Entry> _dirty = new();
        private readonly Queue<PlanNode> _deferred = new();
        private readonly List<Target> _newLinks = [];
        private readonly List<Entry> _calls = [];
        private int _cutPass;
        private Entry? _parent;
        private bool _copying;

        public PlanNode Relink(PlanNode root, bool isRoot)
        {
            if (!targets.Any(static pair => !ReferenceEquals(pair.Key, pair.Value)))
            {
                return root;
            }

            // Index the provisional graph without rerunning the user's visitor. Redirected edges
            // make their ancestors dirty, including unchanged members of a cycle.
            Visit(root);
            while (_dirty.TryDequeue(out var entry))
            {
                foreach (var parent in entry.Parents)
                {
                    if (!parent.Dirty)
                    {
                        parent.Dirty = true;
                        _dirty.Enqueue(parent);
                    }
                }
            }

            SelectCuts();
            _copying = true;
            var result = Visit(root);
            while (_deferred.TryDequeue(out var plan))
            {
                Visit(plan);
            }

            foreach (var target in _newLinks)
            {
                if (variables.GetReads(target.Plan) is { IsEmpty: false } reads)
                {
                    throw isRoot && variables.GetReads(result) is { IsEmpty: false } rootReads
                        ? ThrowHelper.UnboundVariables(result, rootReads)
                        : ThrowHelper.UnboundRecursiveVariables(target.Plan, reads);
                }
            }

            return result;
        }

        public override PlanNode Visit(PlanNode node)
        {
            if (_copying)
            {
                var entry = _entries[node];
                if (!entry.Dirty)
                {
                    return node;
                }

                if (entry.Result is not { } result)
                {
                    if (entry.Active)
                    {
                        throw new System.Diagnostics.UnreachableException(
                            "Foam encountered an uncut cycle while rewriting the plan.");
                    }

                    entry.Active = true;
                    result = node.Accept(this);
                    entry.Active = false;
                    entry.Result = result;
                    if (entry.Link is { } link)
                    {
                        link.Plan = result;
                    }
                }
                return result;
            }

            var parent = _parent;
            var firstVisit = !_entries.TryGetValue(node, out var current);
            if (firstVisit)
            {
                current = new Entry(node);
                _entries.Add(node, current);
            }

            if (parent is not null)
            {
                current!.Parents.Add(parent);
                (parent.Children ??= []).Add(current);
            }

            if (firstVisit)
            {
                _parent = current;
                node.Accept(this);
                _parent = parent;
            }

            return node;
        }

        private void SelectCuts()
        {
            // Dropping a DFS tree edge can hide a second path through a completed node.
            // Restart in that case. A pass that only cuts closing edges proves the remaining
            // copy dependencies are acyclic. Every restart removes a new call edge.
            bool restart;
            do
            {
                _cutPass++;
                restart = false;
                // Include components reached only through a cut; the copy defers those targets.
                foreach (var entry in _entries.Values)
                {
                    if (FindCut(entry))
                    {
                        restart = true;
                        break;
                    }
                }
            } while (restart);
        }

        private bool FindCut(Entry entry)
        {
            if (!entry.Dirty)
            {
                return false;
            }

            if (entry.Active)
            {
                System.Diagnostics.Debug.Assert(_calls.Count > entry.CallDepth);
                var last = _calls.Count - 1;
                var cut = _calls[last];
                for (var i = last; i >= entry.CallDepth; i--)
                {
                    if (variables.GetReads(_calls[i].CallTarget!.Node).IsEmpty)
                    {
                        cut = _calls[i];
                        break;
                    }
                }

                cut.Cut = true;
                // Even the last call can be a tree edge when the closing edge is structural.
                return !ReferenceEquals(cut.CallTarget, entry);
            }

            if (entry.CutPass == _cutPass)
            {
                return false;
            }

            entry.CutPass = _cutPass;
            entry.CallDepth = _calls.Count;
            entry.Active = true;
            var restart = false;
            if (entry.CallTarget is { } target)
            {
                if (!entry.Cut)
                {
                    _calls.Add(entry);
                    restart = FindCut(target);
                    _calls.RemoveAt(_calls.Count - 1);
                }
            }
            else if (entry.Children is { } children)
            {
                foreach (var child in children)
                {
                    if (FindCut(child))
                    {
                        restart = true;
                        break;
                    }
                }
            }

            entry.Active = false;
            return restart;
        }

        protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        {
            if (node.Plan is not { } plan)
            {
                return node;
            }

            var target =
                targets.TryGetValue(plan, out var replacement) && replacement is not null
                    ? (PlanNode<TStep, TResult>)replacement
                    : plan;
            if (!_copying)
            {
                if (!ReferenceEquals(target, plan))
                {
                    var call = _parent!;
                    call.Dirty = true;
                    _dirty.Enqueue(call);
                }

                Visit(target);
                _parent!.CallTarget = _entries[target];
                return node;
            }

            var entry = _entries[target];
            if (_entries[node].Cut && entry.Dirty)
            {
                if (entry.Link is null)
                {
                    entry.Link = new Target { Plan = entry.Result! };
                    _newLinks.Add(entry.Link);
                    if (entry.Result is null)
                    {
                        _deferred.Enqueue(target);
                    }
                }

                return Link(node, entry.Link);
            }

            var rewritten = VisitAndConvert(target);
            if (!ReferenceEquals(plan, rewritten)
                && node is RecursiveCallNode<TRoot, TStep, TResult>)
            {
                var link = new Target { Plan = rewritten };
                _newLinks.Add(link);
                return Link(node, link);
            }

            return node.Update(rewritten);
        }

        // Only a completed graph escapes this visitor. A back edge can therefore refer to the
        // final callee without asking for it while the recursive component is being copied.
        private static CallNode<TRoot, TStep, TResult> Link<TRoot, TStep, TResult>(
            CallNode<TRoot, TStep, TResult> node,
            Target target)
            where TStep : IStep<TResult>
            => new RecursiveCallNode<TRoot, TStep, TResult>(
                node.Create,
                () => (PlanNode<TStep, TResult>)target.Plan,
                node.ParametersRead,
                node.Contract,
                node.DeclaredErrors,
                node.Location)
            {
                ChildArgument = node.ChildArgument,
                ForwardedChildInput = node.ForwardedChildInput,
                CallNumber = node.CallNumber
            };

        private sealed class Target
        {
            public PlanNode Plan { get; set; } = null!;
        }

        private sealed class Entry(PlanNode node)
        {
            public PlanNode Node { get; } = node;

            public List<Entry> Parents { get; } = [];

            public List<Entry>? Children { get; set; }

            public Entry? CallTarget { get; set; }

            public bool Dirty { get; set; }

            public bool Active { get; set; }

            public bool Cut { get; set; }

            public int CallDepth { get; set; }

            public int CutPass { get; set; }

            public PlanNode? Result { get; set; }

            public Target? Link { get; set; }
        }
    }
}
