using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using static Foam.Analyzers.Analysis.PlanAnalysisState;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Checks scope and resource requirements and tracks dependencies across regions.
/// </summary>
internal sealed class ResourceAnalysis(PlanAnalysisState analysis, PlanAnalysis walker)
{
    private ConcurrentBranch? _concurrentBranch;

    public FlowResult AnalyzeConcurrentBranch(
        PlanOperationInfo operation,
        FlowState state,
        Region region,
        out SortedSet<string>? resources)
    {
        var parent = _concurrentBranch;
        var branch = new ConcurrentBranch(region, parent);
        _concurrentBranch = branch;
        try
        {
            return walker.Analyze(operation, state, region);
        }
        finally
        {
            _concurrentBranch = parent;
            resources = branch.Resources;
        }
    }

    public void ReportSharedResources(WhenAllOperationInfo operation, SortedSet<string>?[] branches)
    {
        Dictionary<string, int>? firstUses = null;
        for (var i = 0; i < branches.Length; i++)
        {
            if (branches[i] is not { } resources)
            {
                continue;
            }

            firstUses ??= [with(StringComparer.Ordinal)];
            foreach (var resource in resources)
            {
                if (!firstUses.TryGetValue(resource, out var first))
                {
                    firstUses.Add(resource, i);
                }
                else if (first >= 0)
                {
                    firstUses[resource] = -1;
                    var left =
                        analysis.AuthoredText(operation.Children[first].Location) ?? TupleItems.BranchNames[first];
                    var right = analysis.AuthoredText(operation.Children[i].Location) ?? TupleItems.BranchNames[i];
                    var type = DisplayType(resource);
                    analysis.Diagnostics.Add(
                        FoamDiagnosticBuilder
                            .Create(Errors.SharedConcurrentResource, operation.Location)
                            .What($"'{left}' and '{right}' use scoped resource '{type}' at the same time.")
                            .Found($"WhenAll runs both, and '{type}' is supplied outside of it.")
                            .Guide(
                                $"Run the steps one after the other, or supply a separate '{type}' inside each branch. Suppress the warning if '{type}' allows concurrent use.")
                            .Build());
                }
            }
        }
    }

    public void ReportSharedResources(ForEachOperationInfo loop, string call, SortedSet<string> resources)
    {
        var step = analysis.Plan.Owner.Contract.DisplayName;
        foreach (var resource in resources)
        {
            var type = DisplayType(resource);
            analysis.Diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.SharedConcurrentResource, loop.Location)
                    .What($"Several items of '{call}' use scoped resource '{type}' at the same time.")
                    .Found($"ParallelForEach overlaps its items, and '{type}' is supplied outside of the loop.")
                    .Guide(
                        $"Use 'ForEach' to run the items one after the other, or supply a separate '{type}' inside the body. Suppress the warning if '{type}' allows concurrent use.")
                    .Step(step)
                    .Build());
        }
    }

    public CallScopeResult CheckCall(CallOperationInfo operation, StepContract contract, FlowState state, Region region)
    {
        var callText = operation.Source ?? operation.Name ?? contract.Name;
        RecordDependencies(contract, region);
        List<DiagnosticInfo>? diagnostics = null;
        foreach (var fact in contract.Requires)
        {
            if (!region.Has(fact))
            {
                var scope = DisplayType(fact);
                var what = $"'{callText}' requires enclosing scope '{scope}'.";
                var site = state.PathStart;
                var path = site is { } start ? analysis.DescribePath(start) : $"around {callText}";
                var found = $"The path '{path}' does not enter that scope.";
                var builder = FoamDiagnosticBuilder
                    .Create(Errors.MissingScope, operation.Location)
                    .What(what)
                    .Found(found)
                    .Guide(
                        $"Place '{callText}' inside the required '{scope}' scope. Unless '{scope}' is a wrapper, 'Flow.Provide' opens the scope with a value of that type.")
                    .Step(contract.DisplayName)
                    .Fact(fact);
                if (site is { } related && related != operation.Location)
                {
                    builder.At(related.ToLocation());
                }
                (diagnostics ??= []).Add(
                    builder.Build() with
                    {
                        Repair = new ContractRepair.Scope(
                            analysis.Plan.Owner.Contract.Identity,
                            fact,
                            what,
                            found,
                            callText)
                    });
            }
        }
        foreach (var resource in contract.Resources)
        {
            if (!region.Supplies(resource))
            {
                if (analysis.Plan.Owner.Shape.Message is null)
                {
                    analysis.Resources.Add(resource);
                }
                else if (!analysis.IsUnreachableRecovery)
                {
                    var active = new SortedSet<string>(StringComparer.Ordinal);
                    for (var current = region; current is not null; current = current.Parent)
                    {
                        active.UnionWith(current.Resources);
                    }
                    (diagnostics ??= []).Add(
                        MissingResource(
                            analysis.Plan.Owner.Contract,
                            operation.Location,
                            contract,
                            resource,
                            new($"around {callText}", DisplayTypes(active), callText)));
                }
            }
        }
        return new(diagnostics);
    }

    public static DiagnosticInfo MissingResource(
        StepContract owner,
        LocationInfo site,
        StepContract step,
        string resource,
        ResourceRegion context)
    {
        var (region, active, work) = context;
        var resourceType = work is null ? resource.Replace("global::", "") : DisplayType(resource);
        var inputs = owner.Inputs.Where(input => input.StaticType?.RuntimeName == resource).ToArray();
        var body = work ?? "work";
        var exact = inputs
            .Select(input =>
                new FixSuggestion.WrapInProvide(body, $"this.{input.Name}").Render(CompositionStyle.Fluent)
            )
            .ToArray();
        var builder = FoamDiagnosticBuilder
            .Create(Errors.MissingScopedResource, site)
            .What($"'{step.Name}' requires scoped resource '{resourceType}'.")
            .Found($"The region '{region}' supplies '{active}'.")
            .Avoid("Do not supply it only to a sibling branch.")
            .Step(step.DisplayName);
        if (exact.Length != 0)
        {
            builder.FixWithMessage(
                exact.Length == 1 && work is not null ? exact[0] : "",
                $"Supply the resource inside '{owner.Name}.Execute': {DiagnosticChoices.List(exact)}.");
        }
        else
        {
            var example = new FixSuggestion.WrapInProvide(body, $"({resource})resource").Render(
                CompositionStyle.Fluent);
            builder.Guide(
                $"Supply a '{resourceType}' inside '{owner.Name}.Execute' with '{example}'. Replace 'resource' with the actual value.");
        }
        return builder.Build();
    }

    private void RecordDependencies(StepContract contract, Region region)
    {
        if (analysis.IsUnreachableRecovery || analysis.IsUnreachableContinuation)
        {
            return;
        }

        if (_concurrentBranch is not null)
        {
            foreach (var resource in contract.Resources)
            {
                RecordConcurrentUse(resource, region);
            }
            foreach (var resource in contract.OptionalResources)
            {
                RecordConcurrentUse(resource, region);
            }
        }

        analysis.HasUnknownServices |= contract.HasUnknownServices;
        if (contract.Services.Count != 0)
        {
            (analysis.Services ??= [with(StringComparer.Ordinal)]).UnionWith(contract.Services);
        }
        foreach (var resource in contract.OptionalResources)
        {
            if (!region.Supplies(resource))
            {
                (analysis.OptionalResources ??= [with(StringComparer.Ordinal)]).Add(resource);
            }
        }
    }

    private void RecordConcurrentUse(string resource, Region region)
    {
        if (resource == "global::System.Threading.CancellationToken")
        {
            return;
        }

        var current = region;
        for (var branch = _concurrentBranch; branch is not null; branch = branch.Parent)
        {
            for (; !ReferenceEquals(current, branch.Boundary); current = current!.Parent)
            {
                if (current!.Resources.Contains(resource))
                {
                    return;
                }
            }
            (branch.Resources ??= [with(StringComparer.Ordinal)]).Add(resource);
        }
    }

    private sealed record ConcurrentBranch(Region Boundary, ConcurrentBranch? Parent)
    {
        public SortedSet<string>? Resources { get; set; }
    }

    public void RecordChildSupplies(Region region)
    {
        var resources = new HashSet<string>(StringComparer.Ordinal);
        for (var current = region; current is not null; current = current.Parent)
        {
            resources.UnionWith(current.Resources);
        }
        if (analysis.Supplied is null)
        {
            analysis.Supplied = resources;
        }
        else
        {
            analysis.Supplied.IntersectWith(resources);
        }
    }

    public FlowResult AnalyzeProvide(ProvideOperationInfo operation, FlowState state, Region region)
    {
        var type = operation.Type;
        if (type is null)
        {
            var resource = state.Lookup(operation.Name);
            type = resource?.StaticType?.RuntimeName ?? resource?.Type;
        }
        if (type is null)
        {
            var step = analysis.Plan.Owner.Contract.DisplayName;
            var result = analysis.Reject(
                FoamDiagnosticBuilder
                    .Create(Errors.UnknownResourceType, operation.Location)
                    .Step(step)
                    .What($"'{step}' supplies resource '{operation.Name?.Name ?? "Provide"}' with no known type.")
                    .Found($"'{operation.Source ?? "Provide"}' does not expose a concrete scoped resource type.")
                    .Guide("Pass a value with the concrete resource type.")
                    .Avoid("Do not use dynamic for the resource."));

            // The operation is known, but its children cannot be analyzed in the unknown scope.
            // Retain its kind so semantic inspection does not retry it as an unbound call.
            var unknown = result.Node;
            result.Node = FlowOperationInfo.Create(operation.Kind, null, new(operation.Children.Select(_ => unknown)));
            return result;
        }

        var body = walker.Analyze(operation.Children[0], state, new Region(region, default, new([type])));
        if (operation.Children.Count == 2)
        {
            var cancellation = walker.Analyze(operation.Children[1], state.Fork(), region);
            body.Include(cancellation);
            body.Node = FlowOperationInfo.Create(Provide, type, new([body.Node, cancellation.Node]));
        }
        else
        {
            body.Node = FlowOperationInfo.Create(Provide, type, new([body.Node]));
        }
        return body;
    }

    public FlowResult AnalyzeFinally(FinallyOperationInfo operation, FlowState state, Region region)
    {
        // Cleanup can rely only on facts established before the protected computation started.
        var before = state.Fork();
        var source = walker.Analyze(operation.Children[0], state, region);
        var cleanup = CleanupStep(operation.Children[1], before, region, state);
        var node = FlowOperationInfo.Create(Finally, null, new([source.Node, cleanup.Node]));
        if (CannotReturn(cleanup))
        {
            // No source outcome escapes, but both walks still contribute their requirements and nodes.
            return new(source.Value, node) { CanSucceed = false };
        }

        source.CanSucceed &= cleanup.CanSucceed;
        source.Node = node;
        return source;
    }

    public FlowResult AnalyzeUsing(UsingOperationInfo operation, FlowState state, Region region)
    {
        var source = walker.Analyze(operation.Children[0], state, region);
        using var scope = state.EnterScope();
        var release = operation.Children.Count == 3 ? state.Fork() : null;
        state.Bind(operation, source.Value);
        var body = walker.AnalyzeContinuation(operation.Children[1], state, region, source);
        FlowResult? dispose = null;
        if (release is not null)
        {
            // Keep the cleanup checks and node even when the acquire cannot succeed.
            release.Bind(operation, source.Value, index: 1);
            dispose = CleanupStep(operation.Children[2], release, region, state);
        }

        var children = dispose is null
            ? new EquatableArray<PlanOperationInfo>([source.Node, body.Node])
            : new EquatableArray<PlanOperationInfo>([source.Node, body.Node, dispose.Node]);
        var result = source;
        if (source.CanSucceed && (dispose is null || !CannotReturn(dispose)))
        {
            body.Include(source);
            result = body;
        }
        else
        {
            // A failed acquire skips both the body and the release, so its errors can still escape.
            result.CanSucceed = false;
        }

        result.Node = FlowOperationInfo.Create(Using, operation.Binding, children);
        result.Value = body.Value;
        return result;
    }

    // A known fallible cleanup is already diagnosed; don't treat it as an endless call.
    private static bool CannotReturn(FlowResult cleanup)
        => !cleanup.CanSucceed
        && cleanup.Errors.Count == 0
        && !cleanup.HasOpenErrors
        && !cleanup.HasOpenErrorContract
        && !cleanup.HasUnknownCalleeErrors;

    private FlowResult CleanupStep(PlanOperationInfo operation, FlowState state, Region region, FlowState work)
    {
        var childCalls = state.ChildCalls;
        var cleanup = walker.Analyze(operation, state, region);
        if (cleanup.HasOpenErrors || cleanup.Errors.Count > 0)
        {
            var contract = analysis.Plan.Owner.Contract;
            var expression = analysis.AuthoredText(operation.Location) ?? "release";
            var errors = cleanup.HasOpenErrors ? "unknown" : DisplayTypes(cleanup.Errors);
            analysis.Diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.FallibleCleanup, operation.Location.ToLocation())
                    .What($"Cleanup '{expression}' in '{contract.Name}' is fallible.")
                    .Found($"Its error set is '{errors}'.")
                    .Guide("Use an infallible Unit cleanup step for release.")
                    .Avoid("Do not put fallible commit work in cleanup.")
                    .Step(contract.DisplayName)
                    .Build());
        }
        else if (state.ChildCalls != childCalls)
        {
            // The cleanup runs after every outcome, so the child would run in addition to the work.
            work.InvalidateChildCalls();
        }
        return cleanup;
    }

    public readonly record struct ResourceRegion(string Name, string Active, string? Work);

    public readonly record struct CallScopeResult(List<DiagnosticInfo>? Diagnostics);
}
