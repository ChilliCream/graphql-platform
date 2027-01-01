using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;

namespace Foam;

internal sealed class ServiceValidationVisitor(IServiceProviderIsService probe) : PlanVisitor
{
    private readonly Dictionary<(PlanNode Root, int ChildInput, Type? PrivateRoot), PlanVisit> _visited = [];
    private UnboundReadsVisitor? _variables;
    private PlanVisit? _current;
    private readonly HashSet<PlanNode> _reportedMissing = [with(ReferenceEqualityComparer.Instance)];
    private readonly HashSet<(Type StepType, SourceLocation? Location)> _reportedUnchecked = [];
    private ImmutableDictionary<ParameterNode, Argument> _arguments = [];
    private int _childInput = -1;
    private bool _dispatchesChild;
    private SourceLocation? _callerLocation;
    private ImmutableArray<Type> _privatePath = [];
    private readonly Dictionary<
        Type,
        OrderedDictionary<(Type StepType, SourceLocation? Location), ImmutableArray<Type>>?
    > _checked = [];
    private readonly ImmutableArray<PlanServiceSite>.Builder _unchecked =
        ImmutableArray.CreateBuilder<PlanServiceSite>();

    public static IServiceProviderIsService? FindProbe(IServiceProvider services)
        => services as IServiceProviderIsService
        ?? services.GetService(typeof(IServiceProviderIsService)) as IServiceProviderIsService;

    public static PlanValidationResult Validate(PlanNode root, IServiceProvider services)
    {
        if (FindProbe(services) is not { } probe)
        {
            return new(isAvailable: false, missingServices: [], uncheckedSteps: []);
        }

        var visitor = new ServiceValidationVisitor(probe);
        visitor.CheckPlan(root);
        return new(
            isAvailable: true,
            missingServices: visitor.GetMissingServices(),
            uncheckedSteps: visitor._unchecked.ToImmutable());
    }

    public void CheckPlan(PlanNode root) => VisitPlan(root, -1, callerLocation: null);

    public void CheckServices(Type stepType, ImmutableArray<Type> services, SourceLocation? location)
    {
        foreach (var type in services.Distinct())
        {
            if (!_checked.TryGetValue(type, out var sites))
            {
                sites = probe.IsService(type) ? null : [];
                _checked.Add(type, sites);
            }
            if (sites is not null)
            {
                var site = (stepType, location);
                if (!sites.TryAdd(site, _privatePath)
                    && !_privatePath.IsEmpty
                    && sites[site].IsEmpty)
                {
                    sites[site] = _privatePath;
                }
            }
        }
    }

    public ImmutableArray<MissingPlanService> GetMissingServices()
        => [
            .. _checked
                .Where(static pair => pair.Value is not null)
                .Select(static pair => new MissingPlanService(
                    pair.Key,
                    [
                        .. pair.Value!.Select(static site => new PlanServiceSite(site.Key.StepType, site.Key.Location)
                        {
                            PrivatePath = site.Value
                        })
                    ]))
        ];

    // Only a linked plan can introduce a cycle. A shared plan can be checked in more than one input context.
    public override PlanNode Visit(PlanNode node) => node.Accept(this);

    private bool VisitPlan(PlanNode plan, int childInput, SourceLocation? callerLocation)
    {
        // A shared plan can need a site inside a private method even if it was checked as a public plan first.
        var key = (plan, childInput, _privatePath.IsEmpty ? null : _privatePath[0]);
        if (_visited.TryGetValue(key, out var visit))
        {
            if (visit.IsComplete)
            {
                ReportCallerSites(visit, callerLocation);
            }
            else
            {
                // This walk can still find dispatches that need the recursive caller's location.
                (visit.PendingCallers ??= []).Add(callerLocation);
            }
            return visit.DispatchesChild;
        }
        // On recursive re-entry, conservatively assume the supplied child could run.
        visit = new() { DispatchesChild = childInput >= 0 };
        _visited.Add(key, visit);

        var previousInput = _childInput;
        var previousDispatch = _dispatchesChild;
        var previousArguments = _arguments;
        var previousCallerLocation = _callerLocation;
        var previousVisit = _current;
        _current = visit;
        _childInput = childInput;
        _callerLocation = callerLocation;
        _dispatchesChild = false;
        _arguments = [];
        try
        {
            Visit(plan);
            visit.DispatchesChild = _dispatchesChild;
            visit.IsComplete = true;
            if (visit.PendingCallers is { } pending)
            {
                foreach (var caller in pending)
                {
                    ReportCallerSites(visit, caller);
                }
                visit.PendingCallers = null;
            }
            return visit.DispatchesChild;
        }
        finally
        {
            _childInput = previousInput;
            _dispatchesChild = previousDispatch;
            _arguments = previousArguments;
            _callerLocation = previousCallerLocation;
            _current = previousVisit;
        }
    }

    private void ReportCallerSites(PlanVisit visit, SourceLocation? callerLocation)
    {
        if (visit.CallerSitedTypes is { } types
            && (visit.ReplayedCallers ??= []).Add(callerLocation))
        {
            foreach (var stepType in types.Keys)
            {
                ReportUnchecked(stepType, callerLocation);
            }
        }
    }

    private void ReportUnchecked(Type stepType, SourceLocation? location)
    {
        if (_reportedUnchecked.Add((stepType, location)))
        {
            _unchecked.Add(new(stepType, location) { PrivatePath = _privatePath });
        }
    }

    private sealed class PlanVisit
    {
        public bool DispatchesChild { get; set; }

        public bool IsComplete { get; set; }

        public OrderedDictionary<Type, byte>? CallerSitedTypes { get; set; }

        public HashSet<SourceLocation?>? ReplayedCallers { get; set; }

        public List<SourceLocation?>? PendingCallers { get; set; }
    }

    protected internal override PlanNode VisitThen<TRoot, TSource, TResult>(ThenNode<TRoot, TSource, TResult> node)
    {
        var isDeferred = node.Source.NodeType == PlanNodeType.Invoke;
        var source = new Argument(node.Source, _arguments)
        {
            Readers = isDeferred ? (_variables ??= new()).GetReads(node.Continuation.Body) : []
        };
        if (!isDeferred)
        {
            Visit(node.Source);
        }
        VisitBody(node.Continuation, _arguments.SetItem(node.Continuation.Parameter, source));
        if (isDeferred && !source.HasBoundConsumer)
        {
            // Without a known wrapper binding, this could be consumed by a handwritten delegate.
            Visit(node.Source);
        }
        return node;
    }

    protected internal override PlanNode VisitLambda<TRoot, TArgument, TResult>(
        LambdaNode<TRoot, TArgument, TResult> node)
        => VisitBody(node, _arguments.Remove(node.Parameter));

    private PlanNode VisitBody<TRoot, TArgument, TResult>(
        LambdaNode<TRoot, TArgument, TResult> node,
        ImmutableDictionary<ParameterNode, Argument> arguments)
    {
        VisitWithArguments(node.Body, arguments);
        return node;
    }

    private void VisitWithArguments(PlanNode node, ImmutableDictionary<ParameterNode, Argument> arguments)
    {
        var previous = _arguments;
        _arguments = arguments;
        try
        {
            Visit(node);
        }
        finally
        {
            _arguments = previous;
        }
    }

    protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        var plan = node.Plan;
        if (plan is not null && node.IsPrivateComposition)
        {
            var previous = _privatePath;
            _privatePath = previous.Add(typeof(TStep));
            try
            {
                VisitPlan(plan, -1, node.Location);
            }
            finally
            {
                _privatePath = previous;
            }
            return node;
        }

        var contract = node.Contract;
        var dispatchesChild = contract is { DispatchedChildInput: >= 0 };
        var stepType =
            contract?.StepType ?? (contract is null || dispatchesChild ? PlanCaller<TRoot>.Type : typeof(TStep));
        _dispatchesChild |= dispatchesChild && contract!.DispatchedChildInput == _childInput;
        var uncoveredDispatch = dispatchesChild && contract!.DispatchedChildInput != _childInput;
        if (uncoveredDispatch
            || contract is { HasCompleteServices: false, LeafPlan: null }
            || contract is null && plan is null)
        {
            if (node.Location is null && uncoveredDispatch)
            {
                (_current!.CallerSitedTypes ??= []).TryAdd(stepType, 0);
            }
            ReportUnchecked(stepType, node.Location ?? (uncoveredDispatch ? _callerLocation : null));
        }

        if (contract?.Services.IsDefaultOrEmpty == false
            && (!_privatePath.IsEmpty || _reportedMissing.Add(node)))
        {
            CheckServices(stepType, contract.Services, node.Location);
        }

        if (contract?.LeafPlan is { } leafPlan)
        {
            CheckLeaf(leafPlan(), stepType, node.Location);
        }

        if (plan is not null)
        {
            if (node.ForwardedChildInput >= 0 && node.ForwardedChildInput == _childInput)
            {
                _dispatchesChild |= VisitPlan(plan, _childInput, node.Location);
            }
            else if (FindChildArgument(node.ChildArgument, node.ParametersRead) is { } child)
            {
                child.Argument.HasBoundConsumer |= child.Argument.HasOnlyReader(child.Parameter, child.Construction);
                if (VisitPlan(plan, child.Index, node.Location))
                {
                    VisitWithArguments(child.Argument.Node, child.Argument.Arguments);
                }
            }
            else
            {
                VisitPlan(plan, -1, node.Location);
            }
        }
        return node;
    }

    private void CheckLeaf(PlanNode leaf, Type stepType, SourceLocation? callLocation)
    {
        if (leaf.LeafContract is not { } contract)
        {
            // A handwritten step can publish a plan that calls other steps.
            VisitPlan(leaf, -1, callLocation);
            return;
        }

        // The leaf's own location is in another assembly, so the report names the call.
        if (!contract.Services.IsDefaultOrEmpty)
        {
            CheckServices(stepType, contract.Services, callLocation);
        }

        // A leaf runs its child itself, so the plan cannot show which child that is.
        if (!contract.HasCompleteServices || contract.DispatchedChildInput >= 0)
        {
            ReportUnchecked(stepType, callLocation);
        }
    }

    private (int Index, ParameterNode Parameter, PlanNode Construction, Argument Argument)? FindChildArgument(
        (int Index, ParameterNode Child, PlanNode Construction)? binding,
        ImmutableArray<ParameterNode> reads)
    {
        // The call must still read the captured wrapper, and the constructor's child must still
        // come from an Invoke. Replacing either producer with opaque work cannot grant coverage.
        return
            binding is { } child
            && reads.Length == 1
            && _arguments.TryGetValue(reads[0], out var construction)
            && ReferenceEquals(construction.Node, child.Construction)
            && construction.Arguments.TryGetValue(child.Child, out var argument)
            && argument.Node.NodeType == PlanNodeType.Invoke
            ? (child.Index, child.Child, child.Construction, argument)
            : null;
    }

    private sealed class Argument(PlanNode node, ImmutableDictionary<ParameterNode, Argument> arguments)
    {
        public PlanNode Node { get; } = node;

        public ImmutableDictionary<ParameterNode, Argument> Arguments { get; } = arguments;

        public ImmutableArray<UnboundRead> Readers { get; init; }

        public bool HasBoundConsumer { get; set; }

        public bool HasOnlyReader(ParameterNode parameter, PlanNode reader)
        {
            var found = false;
            foreach (var read in Readers)
            {
                if (ReferenceEquals(read.Variable, parameter))
                {
                    if (!ReferenceEquals(read.Reader, reader))
                    {
                        return false;
                    }
                    found = true;
                }
            }
            return found;
        }
    }
}
