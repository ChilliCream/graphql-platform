using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Links the reusable steps and binds independent roots against their contracts.
/// </summary>
internal static class StepGenerator
{
    public static void Register(
        RecordGenerator records,
        IncrementalValuesProvider<DeclarationInfo> steps,
        IncrementalValuesProvider<DeclarationInfo> privateCompositions,
        IncrementalValueProvider<ImmutableArray<StepContract>> invalid,
        IncrementalValueProvider<ForEachAnalysisInput?> forEach)
    {
        var leaves = steps.Where(static step => step.Body is null);
        var compositions = steps.Where(static step => step.Body is not null);
        records.Add(
            leaves
                .Select(static (step, _) => new RecordGenerationInfo(step.Shape, step.Contract))
                .WithTrackingName("Foam.Leaf"),
            "Foam.Leaf");

        var signatures = leaves.Select(static (step, _) => step.Contract).WithTrackingName("Foam.Contract").Collect();
        // A group can introduce an extension class even without a matching factory name.
        var factoryNamespaces = steps
            .Where(static step => step.Contract.IsGrouped)
            .Select(static (step, _) => step.Contract.Namespace)
            .Collect()
            .Select(static (namespaces, _) => namespaces.ToImmutableHashSet(StringComparer.Ordinal));

        // A step can be both a Mocha entry point and a dependency.
        var partition = compositions
            .Select(static (item, token) => new Composition(item, CallDependencies.Collect(item, token)))
            .Collect()
            .Combine(
                privateCompositions
                    .Select(static (item, token) => new Composition(item, CallDependencies.Collect(item, token)))
                    .Collect())
            .Select(static (items, token) => Partition(items.Left, items.Right, token));

        var dependencies = partition.Select(static (value, _) => value.Dependencies);
        var compositionSignatures = dependencies.Select(
            static (items, _) => new EquatableArray<StepContract>(items.Select(static item => item.Owner.Contract)));
        var index = signatures
            .Combine(compositionSignatures)
            .Combine(invalid)
            .Select(
                static (contracts, token) =>
                    new StepContractIndex(
                        new(contracts.Left.Left.AddRange(contracts.Left.Right).AddRange(contracts.Right)),
                        token));

        var linker = new StepDependencyGraph();
        var reusable = dependencies
            .Combine(index)
            .Combine(factoryNamespaces)
            .Select(
                (input, token) =>
                {
                    var ((items, candidates), namespaces) = input;
                    var plans = ImmutableArray.CreateBuilder<BoundPlan>(items.Count);
                    foreach (var item in items)
                    {
                        token.ThrowIfCancellationRequested();
                        var (contracts, scopes) = candidates.GetCandidates(item.Dependencies, namespaces, null);
                        plans.Add(linker.Bind(item.Owner, contracts, scopes, token));
                    }
                    return new EquatableArray<BoundPlan>(plans.MoveToImmutable());
                })
            .WithTrackingName("Foam.Dependencies");

        var linkedLoopContext = reusable
            .Select(static (plans, _) => BoundPlan.NeedLinkedTypes(plans))
            .Combine(forEach)
            .Select(static (pair, _) => pair.Left ? pair.Right : null);
        var graph = reusable
            .Combine(linkedLoopContext)
            .Select(static (pair, _) => (Plans: pair.Left, Context: pair.Right?.Context))
            .Select(
                (input, token) => linker.Link(input.Plans, token, input.Context?.Compilation, input.Context?.Surface))
            .WithTrackingName("Foam.Link");
        var linked = graph.SelectMany(static (result, _) => result);
        var linkedContracts = graph
            .Select(
                static (result, _) =>
                    new EquatableArray<StepContract>(result.Select(static item => item.Output.Contract)))
            .Select(static (contracts, token) => new StepContractIndex(contracts, token));

        var effectiveIndex = index.Combine(linkedContracts).WithTrackingName("Foam.Index");
        var roots = partition
            .Select(static (value, _) => value.Roots)
            .Combine(effectiveIndex)
            .Combine(factoryNamespaces)
            // Join the sparse inspection input once, before expanding the per-root rows.
            .Combine(forEach)
            .SelectMany(
                static (input, token) =>
                {
                    var (((items, (declared, completed)), namespaces), loops) = input;
                    return ProjectCandidates(items, declared, namespaces, completed, loops?.Context, token);
                })
            .WithTrackingName("Foam.Candidates.Root")
            .Select(static (item, token) => Bind(item, token));
        var analyzedRoots = RecordGenerator.AnalyzeRoots(roots);
        var verified = linked
            .SelectMany(static (item, _) => VerifiedContract(item))
            .Collect()
            .Combine(analyzedRoots.SelectMany(static (item, _) => VerifiedContract(item)).Collect());
        var repairIndex = signatures
            .Combine(verified)
            .Select(
                static (input, token) =>
                    new StepContractIndex(
                        new(input.Left.AddRange(input.Right.Left).AddRange(input.Right.Right)),
                        token));
        var declarations = steps
            .Select(static (item, _) => item.Contract)
            .Collect()
            .Combine(invalid)
            .Select(static (pair, _) => new EquatableArray<StepContract>(pair.Left.AddRange(pair.Right)));
        // Only a wrapper is suggested as a scope, so the other roots cannot lead back to a caller.
        var callers = reusable.Combine(roots.Where(static plan => plan.Owner.Contract.HasChild).Collect());
        records.AddAnalyzedDiagnostics(linked, analyzedRoots, repairIndex, declarations, callers);
        records.AddAnalyzed(linked, "Foam.Composition", graph);
        records.AddAnalyzed(analyzedRoots, "Foam.Root");
    }

    private static ImmutableArray<StepContract> VerifiedContract(PlanAnalysisInfo item)
        => item.Output.Contract.PrivateOwnerArity is not null
        || item.Output.Contract.IsPlanUnavailable
        || item.Diagnostics.Any(static issue =>
            Errors.GetDescriptor(issue.DescriptorId).DefaultSeverity == DiagnosticSeverity.Error
        )
            ? []
            : [item.Output.Contract];

    private static ImmutableArray<RootCandidate> ProjectCandidates(
        EquatableArray<Composition> items,
        StepContractIndex index,
        ImmutableHashSet<string> factoryNamespaces,
        StepContractIndex? linkedContracts,
        ForEachAnalysisContext? loopContext,
        CancellationToken cancellationToken)
    {
        var projection = ImmutableArray.CreateBuilder<RootCandidate>(items.Count);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (contracts, namespaces) = index.GetCandidates(item.Dependencies, factoryNamespaces, linkedContracts);
            projection.Add(
                new(
                    item.Owner,
                    contracts,
                    namespaces,
                    item.Owner.Body?.HasUnresolvedTypes == true ? loopContext : null));
        }
        return projection.MoveToImmutable();
    }

    private static BoundPlan Bind(RootCandidate item, CancellationToken cancellationToken)
        => BoundPlan.Bind(
            item.Owner,
            new StepContractIndex(item.Contracts, cancellationToken),
            cancellationToken,
            item.PendingLoop);

    private static CompositionPartition Partition(
        ImmutableArray<Composition> compositions,
        ImmutableArray<Composition> privateCompositions,
        CancellationToken cancellationToken)
    {
        // Keep generated file groups stable when inspection selects another same-named target.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in compositions.Concat(privateCompositions))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var name in item.Dependencies.ShortNames)
            {
                names.Add(name);
            }
        }

        var privateOwners = privateCompositions.IsEmpty
            ? null
            : new HashSet<StepIdentityInfo>(
                privateCompositions.Select(static method => method.Owner.Contract.Identity.PrivateOwner));
        var dependencies = ImmutableArray.CreateBuilder<Composition>();
        var roots = ImmutableArray.CreateBuilder<Composition>();
        foreach (var item in compositions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (names.Contains(item.Owner.Contract.Name)
                || privateOwners?.Contains(item.Owner.Contract.Identity) == true)
            {
                dependencies.Add(item);
            }
            else
            {
                roots.Add(item);
            }
        }
        dependencies.AddRange(privateCompositions);
        return new(new(dependencies.DrainToImmutable()), new(roots.DrainToImmutable()));
    }

    private sealed record Composition(DeclarationInfo Owner, CallDependencies Dependencies);

    private sealed record CompositionPartition(
        EquatableArray<Composition> Dependencies,
        EquatableArray<Composition> Roots);

    private readonly record struct RootCandidate(
        DeclarationInfo Owner,
        EquatableArray<StepContract> Contracts,
        EquatableArray<string> Namespaces,
        ForEachAnalysisContext? PendingLoop);
}
