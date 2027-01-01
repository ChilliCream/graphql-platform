using System.Collections.Immutable;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

internal sealed partial class StepDependencyGraph
{
    internal static AsyncLocal<Func<long, long>?> RoundLimitHook { get; } = new();

    internal static AsyncLocal<Action<StepIdentityInfo>?> MemberAnalysisHook { get; } = new();

    private void LinkRemaining(
        EquatableArray<BoundPlan> plans,
        Dictionary<StepIdentityInfo, int> positions,
        int[] pending,
        List<int>?[] callers,
        Dictionary<StepIdentityInfo, StepContract> completed,
        ImmutableArray<PlanAnalysisInfo>.Builder results,
        CancellationToken cancellationToken,
        Compilation? compilation,
        object? semanticSurface,
        PrivatePlanBodies? privateBodies)
    {
        var remaining = Enumerable
            .Range(0, plans.Count)
            .Where(i => pending[i] != 0)
            .OrderBy(i => plans[i].Owner.Contract.DisplayName, StringComparer.Ordinal)
            .ThenBy(i => plans[i].Owner.Contract.Arity)
            .ToArray();
        var rank = new int[plans.Count];
        for (var i = 0; i < remaining.Length; i++)
        {
            rank[remaining[i]] = i;
        }

        var edges = new List<RecursiveEdge>?[plans.Count];
        foreach (var i in remaining)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var call in plans[i].Calls)
            {
                if (!call.Imported
                    && call.Contract is { } target
                    && positions.TryGetValue(target.Identity, out var to)
                    && pending[to] != 0)
                {
                    (edges[i] ??= []).Add(new(to, call.Location));
                }
            }
            edges[i]?.Sort((left, right) => rank[left.Target].CompareTo(rank[right.Target]));
        }

        var components = FindComponents(remaining, edges, pending, callers, cancellationToken);
        for (var i = components.Count - 1; i >= 0; i--)
        {
            var component = components[i];
            if (component.Count == 1
                && edges[component[0]]?.Exists(edge => edge.Target == component[0]) != true)
            {
                var result = Analyze(
                    plans[component[0]],
                    completed,
                    cancellationToken,
                    compilation,
                    semanticSurface,
                    privateBodies);
                results.Add(result);
                completed[result.Output.Contract.Identity] = result.Output.Contract;
                continue;
            }

            component.Sort((left, right) => rank[left].CompareTo(rank[right]));
            if (component.Any(index => plans[index].Owner.Contract.PrivateOwnerArity is not null))
            {
                RejectPrivateCycle(component, plans, edges, completed, results, cancellationToken);
                continue;
            }
            LinkGroup(
                component,
                plans,
                positions,
                edges,
                completed,
                results,
                cancellationToken,
                compilation,
                privateBodies);
        }
    }

    private static void RejectPrivateCycle(
        List<int> component,
        EquatableArray<BoundPlan> plans,
        List<RecursiveEdge>?[] edges,
        Dictionary<StepIdentityInfo, StepContract> completed,
        ImmutableArray<PlanAnalysisInfo>.Builder results,
        CancellationToken cancellationToken)
    {
        var first = component.First(index => plans[index].Owner.Contract.PrivateOwnerArity is not null);
        var source = plans[first].Owner;
        var identity = source.Contract.Identity;
        var site = source.Body!.Location;
        var message = string.Format(PrivateMethodDiagnostics_Cycle, identity.PrivateOwner.DisplayName, identity.Name);
        foreach (var index in component)
        {
            var member = plans[index].Owner.Contract.Identity;
            if (member.PrivateOwnerArity is not null
                && edges[index]?.Find(edge => plans[edge.Target].Owner.Contract.Identity == member.PrivateOwner)
                    is { Site.Path: not null } call)
            {
                site = call.Site;
                message = string.Format(
                    PrivateMethodDiagnostics_OperationCycle,
                    member.PrivateOwner.DisplayName,
                    member.Name);
                break;
            }
        }
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.PrivateMethodUsage, site)
            .Step(identity.PrivateOwner.DisplayName)
            .What(message)
            .Build() with
        {
            PrivateBodySite = true
        };
        foreach (var index in component)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owner = plans[index].Owner;
            var contract = owner.Contract with { HasRejectedPlan = true, HasUnreliableErrors = true };
            completed[contract.Identity] = contract;
            results.Add(new(new RecordGenerationInfo(owner.Shape, contract), new([diagnostic])));
        }
    }

    private static List<List<int>> FindComponents(
        int[] remaining,
        List<RecursiveEdge>?[] edges,
        int[] pending,
        List<int>?[] callers,
        CancellationToken cancellationToken)
    {
        // Finish a walk along calls, then walk the reverse graph in decreasing finish order.
        // Both walks are iterative: the source graph can be deeper than the generator stack.
        var visited = new bool[edges.Length];
        var finished = new List<int>(remaining.Length);
        var walk = new Stack<(int Node, int Next)>();
        foreach (var start in remaining)
        {
            if (visited[start])
            {
                continue;
            }
            visited[start] = true;
            walk.Push((start, 0));
            while (walk.Count > 0)
            {
                var frame = walk.Pop();
                cancellationToken.ThrowIfCancellationRequested();
                if (edges[frame.Node] is not { } outgoing || frame.Next == outgoing.Count)
                {
                    finished.Add(frame.Node);
                    continue;
                }
                walk.Push((frame.Node, frame.Next + 1));
                var to = outgoing[frame.Next].Target;
                if (!visited[to])
                {
                    visited[to] = true;
                    walk.Push((to, 0));
                }
            }
        }

        var components = new List<List<int>>();
        var reverse = new Stack<int>();
        for (var i = finished.Count - 1; i >= 0; i--)
        {
            var start = finished[i];
            if (!visited[start])
            {
                continue;
            }
            var component = new List<int>();
            components.Add(component);
            visited[start] = false;
            reverse.Push(start);
            while (reverse.Count > 0)
            {
                var node = reverse.Pop();
                cancellationToken.ThrowIfCancellationRequested();
                component.Add(node);
                if (callers[node] is not { } incoming)
                {
                    continue;
                }
                foreach (var caller in incoming)
                {
                    if (pending[caller] != 0 && visited[caller])
                    {
                        visited[caller] = false;
                        reverse.Push(caller);
                    }
                }
            }
        }
        return components;
    }

    private static void LinkGroup(
        List<int> component,
        EquatableArray<BoundPlan> plans,
        Dictionary<StepIdentityInfo, int> positions,
        List<RecursiveEdge>?[] edges,
        Dictionary<StepIdentityInfo, StepContract> completed,
        ImmutableArray<PlanAnalysisInfo>.Builder results,
        CancellationToken cancellationToken,
        Compilation? compilation,
        PrivatePlanBodies? privateBodies)
    {
        var declared = component.Select(i => plans[i].Owner.Contract).ToArray();
        var members = new EquatableArray<StepIdentityInfo>(declared.Select(static contract => contract.Identity));
        var success = new Dictionary<StepIdentityInfo, bool>(members.Count);
        var recursion = new RecursiveAnalysisContext(
            success,
            plans,
            positions,
            completed,
            cancellationToken,
            compilation,
            privateBodies);
        var bottom = declared
            .Select(static contract =>
                contract with
                {
                    IsSynchronous = false,
                    Errors = default,
                    ErrorTypes = default,
                    Services = default,
                    Resources = default,
                    OptionalResources = default,
                    Supplies = default,
                    HasUnknownCalleeErrors = false,
                    HasUnknownServices = false,
                    HasUnknownResultFacts = false,
                    HasOpenErrorContract = false
                }
            )
            .ToArray();
        var hasWrapper = declared.Any(static contract => contract.HasChild);
        var round = new PlanAnalysisInfo[component.Count];
        var canSucceed = new bool[component.Count];
        var next = new StepContract[component.Count];
        var rejected = new bool[component.Count];
        var hasRejection = false;
        var stable = false;
        var exhausted = false;
        var observeAnalysis = MemberAnalysisHook.Value;
        var memberSet = new HashSet<StepIdentityInfo>(members);
        var bound = RoundLimit(component, plans, completed, memberSet, cancellationToken, out var monotone);
        if (RoundLimitHook.Value is { } hook)
        {
            bound = Math.Max(1, Math.Min(bound, hook(bound)));
        }

        if (monotone)
        {
            stable = TryLinkInPlace();
        }

        // Keep the original round boundaries for transfers that can shrink or reject.
        // Each restart rejects at least one more member and starts the others from bottom.
        for (var phase = 0; !stable && phase <= component.Count; phase++)
        {
            for (var i = 0; i < component.Count; i++)
            {
                completed[members[i]] = rejected[i] ? bottom[i] with { IsInvalid = true } : bottom[i];
                success[members[i]] = false;
            }

            var restart = false;
            long iteration = 0;
            for (; iteration < bound; iteration++)
            {
                for (var i = 0; i < component.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (rejected[i])
                    {
                        continue;
                    }

                    next[i] = AnalyzeMember(i);
                }

                var changed = false;
                var shrank = false;
                for (var i = 0; i < component.Count; i++)
                {
                    if (rejected[i])
                    {
                        continue;
                    }

                    // A binding error can cut off the transfer itself. Flow diagnostics such as
                    // an unreachable handler are provisional until the contracts converge.
                    var diagnostics = round[i].Diagnostics;
                    var permanent = diagnostics.Any(static issue => Errors.IsPlanBindingError(issue.DescriptorId));
                    var before = completed[members[i]];
                    var lost = LosesEffects(before, next[i]) || (success[members[i]] && !canSucceed[i]);
                    if (!hasWrapper && (permanent || lost && diagnostics.Any(IsError)))
                    {
                        rejected[i] = true;
                        restart = true;
                        hasRejection = true;
                        continue;
                    }

                    shrank |= lost;
                    changed |= next[i] != before || canSucceed[i] != success[members[i]];
                    completed[members[i]] = next[i];
                    success[members[i]] = canSucceed[i];
                }

                if (shrank || restart)
                {
                    if (shrank)
                    {
                        restart = false;
                    }
                    break;
                }
                if (!changed || hasWrapper)
                {
                    stable = true;
                    break;
                }
            }
            if (!restart)
            {
                exhausted = iteration == bound;
                break;
            }
        }

        var limitDiagnostic = exhausted ? ReportRoundLimit(plans[component[0]].Owner, members) : null;
        var group = new HashSet<int>(component);
        // The cycle is a property of the component, not just of the declarations that report FOAM203.
        var rejectedCycle = stable && (hasWrapper || Enumerable.Range(0, component.Count).Any(ReportsCycle));
        for (var i = 0; i < component.Count; i++)
        {
            var plan = plans[component[i]];
            var item = round[i];
            var output = item.Output;
            var contract = output.Contract;
            if (!stable || rejected[i])
            {
                contract = bottom[i] with { IsInvalid = true };
                var diagnostics = rejected[i] ? item.Diagnostics : default;
                if (i == 0 && limitDiagnostic is not null)
                {
                    diagnostics = new([.. diagnostics, limitDiagnostic]);
                }
                item = new(
                    limitDiagnostic is null
                        ? new RecordGenerationInfo(plan.Owner.Shape, contract)
                        : new RoundLimitedRecordGenerationInfo(plan.Owner.Shape, contract),
                    diagnostics);
            }
            else if (ReportsCycle(i))
            {
                var diagnostic = ReportCycle(
                    component[i],
                    plans,
                    edges,
                    group,
                    declared[i].HasChild,
                    cancellationToken);
                contract = contract with { HasUnreliableErrors = true };
                item = new(new RecordGenerationInfo(output.Shape, contract), new([diagnostic]));
            }
            else
            {
                if (hasRejection)
                {
                    // Keep the body so the publisher can block all links to the original rejection.
                    // Its partial effects must not be exported as an executable step contract.
                    contract = bottom[i] with { IsInvalid = true };
                }
                else
                {
                    if (rejectedCycle)
                    {
                        contract = contract with { HasUnreliableErrors = true };
                    }
                }
                item = item with
                {
                    Output = new RecursiveRecordGenerationInfo(output.Shape, contract, output.Plan, members)
                    {
                        Authored = output.Authored,
                        CountedAnswers = output.CountedAnswers,
                        SelectedSteps = output.SelectedSteps
                    }
                };
            }
            results.Add(item);
            completed[members[i]] = contract;
        }

        bool ReportsCycle(int i)
            => declared[i].HasChild
            || !hasWrapper
                && !hasRejection
                && !canSucceed[i]
                && round[i].Output.Contract
                    is { Errors.Count: 0, HasUnknownCalleeErrors: false, HasOpenErrorContract: false };

        StepContract AnalyzeMember(int i)
        {
            observeAnalysis?.Invoke(members[i]);
            var linked = plans[component[i]].WithCompletedContracts(completed);
            round[i] = new PlanAnalysis(
                linked,
                cancellationToken,
                recursion,
                linkedTypes: linked.BindLinkedTypes(compilation, cancellationToken),
                privateBodies: privateBodies).Analyze(out canSucceed[i]);
            return round[i].Output.Contract with
            {
                Inputs = declared[i].Inputs,
                Ensures = declared[i].Ensures,
                HasUnknownResultFacts = false
            };
        }

        bool TryLinkInPlace()
        {
            var indices = new Dictionary<int, int>(members.Count);
            var dirty = new bool[members.Count];
            for (var i = 0; i < members.Count; i++)
            {
                indices.Add(component[i], i);
                completed[members[i]] = bottom[i];
                success[members[i]] = false;
                dirty[i] = true;
            }

            var callers = new List<int>?[members.Count];
            var callees = new List<int>?[members.Count];
            for (var i = 0; i < members.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var edge in edges[component[i]]!)
                {
                    if (indices.TryGetValue(edge.Target, out var target))
                    {
                        (callees[i] ??= []).Add(target);
                        (callers[target] ??= []).Add(i);
                    }
                }
            }

            var order = FinishOrder(callees, cancellationToken);
            for (long iteration = 0; iteration < bound; iteration++)
            {
                var changed = false;
                foreach (var i in order)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!dirty[i])
                    {
                        continue;
                    }

                    dirty[i] = false;
                    var member = members[i];
                    var contract = AnalyzeMember(i);
                    var before = completed[member];
                    var succeeded = success[member];
                    if (round[i].Diagnostics.Any(static issue => Errors.IsPlanBindingError(issue.DescriptorId))
                        || LosesEffects(before, contract)
                        || succeeded && !canSucceed[i])
                    {
                        return false;
                    }

                    if (contract == before && canSucceed[i] == succeeded)
                    {
                        continue;
                    }

                    changed = true;
                    completed[member] = contract;
                    success[member] = canSucceed[i];
                    foreach (var caller in callers[i]!)
                    {
                        dirty[caller] = true;
                    }
                }

                if (!changed)
                {
                    return true;
                }
            }

            return false;
        }

        static bool IsError(DiagnosticInfo issue)
            => Errors.GetDescriptor(issue.DescriptorId).DefaultSeverity == DiagnosticSeverity.Error;
    }

    private static List<int> FinishOrder(List<int>?[] callees, CancellationToken cancellationToken)
    {
        // The component and its call lists are sorted by name. Keep the publication order
        // independent of this walk, which starts at the name-first member of the SCC.
        var order = new List<int>(callees.Length);
        var seen = new bool[callees.Length];
        var walk = new Stack<(int Node, int Next)>();
        seen[0] = true;
        walk.Push((0, 0));
        while (walk.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (node, next) = walk.Pop();
            if (callees[node] is not { } outgoing || next == outgoing.Count)
            {
                order.Add(node);
                continue;
            }

            walk.Push((node, next + 1));
            var target = outgoing[next];
            if (!seen[target])
            {
                seen[target] = true;
                walk.Push((target, 0));
            }
        }

        return order;
    }

    // Compute the round bound and check whether the monotone schedule can be used in one walk.
    private static long RoundLimit(
        List<int> component,
        EquatableArray<BoundPlan> plans,
        Dictionary<StepIdentityInfo, StepContract> completed,
        HashSet<StepIdentityInfo> members,
        CancellationToken cancellationToken,
        out bool monotone)
    {
        // Only admit transfers that merge errors/dependencies and can gain success.
        // An error name must have one accessible metadata value throughout the group:
        // otherwise the order could change an overwrite or a sticky binding rejection.
        monotone = true;
        var errorTypes = new Dictionary<string, ErrorTypeInfo>(StringComparer.Ordinal);

        // Every local error comes from an authored failure site; supplied resource types
        // come from Provide sites or callee contracts. Overcount occurrences (and count
        // imported contracts too) rather than building a set of names just for the bound.
        long facts = 5; // Success, the three effect flags, and error metadata.
        var walk = new Stack<(PlanOperationInfo Operation, bool ReadByAnalysis)>();
        foreach (var index in component)
        {
            var plan = plans[index];
            monotone &= plan.Owner.Shape.Message is null && IsClosed(plan.Owner.Contract);
            foreach (var binding in plan.Calls)
            {
                if (binding.Contract is not { } target)
                {
                    monotone = false;
                    continue;
                }

                if (!binding.Imported && members.Contains(target.Identity))
                {
                    continue;
                }

                var contract =
                    !binding.Imported && completed.TryGetValue(target.Identity, out var linked) ? linked : target;
                if (monotone)
                {
                    monotone = IsClosed(contract) && contract.ErrorTypes.All(AddErrorType);
                }

                facts +=
                    2L * contract.Errors.Count
                    + contract.Services.Count
                    + contract.Resources.Count
                    + contract.OptionalResources.Count
                    + contract.Supplies.Count;
            }
            walk.Push((plan.Owner.Body!.Root, true));
            while (walk.Count != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (operation, readByAnalysis) = walk.Pop();
                if (operation is FailOperationInfo or ProvideOperationInfo)
                {
                    facts += 2;
                }
                if (operation is ResultCallOperationInfo result)
                {
                    facts += 2L * result.Errors.Count;
                }
                if (monotone && readByAnalysis)
                {
                    monotone = operation switch
                    {
                        CallOperationInfo => true,
                        ChoiceOperationInfo { FailureBinding: null } => true,
                        ProjectionOperationInfo { Kind: PlanOperationKind.Ok or PlanOperationKind.Select } => true,
                        FailOperationInfo { Type: not null } fail => fail.ErrorType is null
                            || AddErrorType(fail.ErrorType),
                        // A Map projects only a value. Its continuation cannot add effects or fail.
                        ContinuationOperationInfo { Syntax.Form: PlanForm.Map } map => map.Children[1]
                            is ProjectionOperationInfo { Kind: PlanOperationKind.Select },
                        _ => false
                    };
                }

                if (operation is CallOperationInfo call)
                {
                    foreach (var argument in call.Arguments)
                    {
                        if (argument.Computation is { } child)
                        {
                            // The bound counts these too, but a non-wrapper never analyzes them.
                            walk.Push((child, false));
                        }
                    }
                }

                foreach (var child in operation.Children)
                {
                    walk.Push((child, readByAnalysis));
                }
            }
        }

        // Every changing round in a phase raises a member; include the stable round.
        return facts > (long.MaxValue - 1) / component.Count ? long.MaxValue : facts * component.Count + 1;

        bool AddErrorType(ErrorTypeInfo type)
        {
            if (type.AccessScopes.Count != 0)
            {
                return false;
            }

            if (errorTypes.TryGetValue(type.Name, out var previous))
            {
                return previous == type;
            }

            errorTypes.Add(type.Name, type);
            return true;
        }

        static bool IsClosed(StepContract contract)
            => !contract.HasChild
            && !contract.IsPlanUnavailable
            && !contract.HasOpenErrorContract
            && !contract.HasUnknownCalleeErrors
            && contract.MessageErrorSource == MessageErrorSource.None;
    }

    private static bool LosesEffects(StepContract before, StepContract after)
        => Loses(before.Errors, after.Errors)
        || Loses(before.Services, after.Services)
        || Loses(before.Resources, after.Resources)
        || Loses(before.OptionalResources, after.OptionalResources)
        || Loses(before.Supplies, after.Supplies)
        || (before.HasUnknownCalleeErrors && !after.HasUnknownCalleeErrors)
        || (before.HasOpenErrorContract && !after.HasOpenErrorContract)
        || (before.HasUnknownServices && !after.HasUnknownServices);

    private static bool Loses(EquatableArray<string> before, EquatableArray<string> after)
    {
        if (before.Equals(after))
        {
            return false;
        }

        foreach (var effect in before)
        {
            if (!after.Contains(effect))
            {
                return true;
            }
        }
        return false;
    }

    private static DiagnosticInfo ReportRoundLimit(DeclarationInfo owner, EquatableArray<StepIdentityInfo> members)
    {
        var names = DiagnosticChoices.List(DiagnosticChoices.DisplayNames(members));
        return FoamDiagnosticBuilder
            .Create(Errors.UnrecognizedPlanConstruct, owner.Body!.Location)
            .Step(DiagnosticChoices.Identity(owner.Contract.Identity))
            .What(string.Format(StepDependencyGraph_ReportRoundLimit_What, names))
            .Found(StepDependencyGraph_ReportRoundLimit_Found)
            .Guide(StepDependencyGraph_ReportRoundLimit_Guide)
            .Build();
    }

    private static DiagnosticInfo ReportCycle(
        int start,
        EquatableArray<BoundPlan> plans,
        List<RecursiveEdge>?[] edges,
        HashSet<int> group,
        bool wrapper,
        CancellationToken cancellationToken)
    {
        var seen = new HashSet<int> { start };
        var path = new List<RecursiveEdge>();
        var walk = new Stack<(int Node, int Next)>();
        walk.Push((start, 0));
        while (walk.Count > 0)
        {
            var frame = walk.Pop();
            cancellationToken.ThrowIfCancellationRequested();
            if (edges[frame.Node] is not { } outgoing || frame.Next == outgoing.Count)
            {
                path.RemoveAt(path.Count - 1);
                continue;
            }
            walk.Push((frame.Node, frame.Next + 1));
            var edge = outgoing[frame.Next];
            if (edge.Target == start)
            {
                path.Add(edge);
                break;
            }
            if (group.Contains(edge.Target) && seen.Add(edge.Target))
            {
                path.Add(edge);
                walk.Push((edge.Target, 0));
            }
        }

        var owner = plans[start].Owner;
        var step = DiagnosticChoices.Identity(owner.Contract.Identity);
        var builder = FoamDiagnosticBuilder.Create(Errors.CyclicDependency, owner.Body!.Location).Step(step);
        if (wrapper)
        {
            builder
                .What(string.Format(StepDependencyGraph_ReportCycle_What, step))
                .Guide(StepDependencyGraph_ReportCycle_Guide);
        }
        else
        {
            var steps = new[] { owner.Contract.Identity }.Concat(
                path.Take(path.Count - 1).Select(edge => plans[edge.Target].Owner.Contract.Identity));
            var names = DiagnosticChoices.DisplayNames(steps).Take(5).ToArray();
            var display = DiagnosticChoices.ListWithRemaining(string.Join(" → ", names.Append(names[0])), path.Count);
            builder
                .What(string.Format(StepDependencyGraph_ReportCycle_WhatNoExitPath, step))
                .Found(string.Format(StepDependencyGraph_ReportCycle_Found, display))
                .Guide(StepDependencyGraph_ReportCycle_GuideExitPath);
        }
        return builder.Build() with { AdditionalLocations = new(path.Select(static edge => edge.Site)) };
    }

    private readonly record struct RecursiveEdge(int Target, LocationInfo Site);
}
