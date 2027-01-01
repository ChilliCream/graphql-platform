using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Generators;

/// <summary>
/// One cache per declaration surface. A driver may fork, so entries contain
/// immutable results and the cache never assumes a particular edit order.
/// </summary>
internal sealed class DeclarationInspectionCache(ConditionalWeakTable<SyntaxTree, SyntaxTree> equivalentTrees)
{
    private readonly ConditionalWeakTable<SyntaxTree, FileInspection> _files = new();
    private readonly ConditionalWeakTable<SyntaxTree, ConcurrentDictionary<int, PlanNodeSemanticInput>> _plans = new();
    private readonly ConditionalWeakTable<Compilation, FactoryRecovery> _recoveries = new();
    private readonly ConcurrentDictionary<EquatableArray<StepIdentityInfo>, FactoryDeclarations> _factories = new();
    private readonly object _importsLock = new();
    private EquatableArray<int>? _globalImportTreeIndices;

    public PlanRejectionChecks Rejections { get; } = new();

    public ImmutableArray<InspectionInfo> Inspect(Compilation compilation, CancellationToken cancellationToken)
        => InspectBatch(compilation, cancellationToken).Declarations;

    public InspectionBatch InspectBatch(Compilation compilation, CancellationToken cancellationToken)
    {
        var csharpCompilation = (CSharpCompilation)compilation;
        if (!LanguageVersionInspector.IsSupported(csharpCompilation))
        {
            // LanguageVersionGenerator reports an error in place of these steps.
            return new([], ForEach: null);
        }

        EquatableArray<int> globalImportTreeIndices;
        lock (_importsLock)
        {
            globalImportTreeIndices = _globalImportTreeIndices ??= FactoryUsingResolver.FindGlobalImportTreeIndices(
                csharpCompilation,
                cancellationToken);
        }
        // Tree ordinals survive body-only edits. Resolve symbols against the current compilation.
        var usingResolver = new FactoryUsingResolver(csharpCompilation, globalImportTreeIndices, cancellationToken);
        var trees = csharpCompilation.SyntaxTrees;
        var files = new FileInspection[trees.Length];
        var hasOverloads = false;
        for (var i = 0; i < files.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_files.TryGetValue(trees[i], out var file) || !file.HasCurrentDependencies(compilation))
            {
                file = InspectFile(
                    csharpCompilation,
                    trees[i],
                    usingResolver,
                    new OverloadBinder(csharpCompilation, declarations: null),
                    cancellationToken);
                if (!file.HasOverloads)
                {
                    file = Remember(trees[i], file);
                }
            }
            files[i] = file;
            hasOverloads |= file.HasOverloads;
        }
        if (hasOverloads)
        {
            BindOverloads(csharpCompilation, files, usingResolver, cancellationToken);
        }

        var results = ImmutableArray.CreateBuilder<InspectionInfo>();
        ImmutableArray<DeclarationInfo>.Builder? pendingLoops = null;
        HashSet<DiagnosticInfo>? reservedNames = null;
        HashSet<(string Id, LocationInfo Location)>? sharedSites = null;
        var factoryCollisions = new GroupedFactoryCollisions(compilation, cancellationToken);
        foreach (var file in files)
        {
            foreach (var inspection in file.Results)
            {
                var result = factoryCollisions.Inspect(inspection);
                if (result.Diagnostics.Any(static issue =>
                        issue.SharedDeclarationSite || issue.DescriptorId == Errors.ReservedStepType.Id
                    ))
                {
                    var issues = new EquatableArray<DiagnosticInfo>(
                        result.Diagnostics.Where(issue =>
                            issue.SharedDeclarationSite
                                ? (sharedSites ??= []).Add((issue.DescriptorId, issue.Location))
                                : issue.DescriptorId != Errors.ReservedStepType.Id || (reservedNames ??= []).Add(issue)
                        ));
                    results.Add(result with { Diagnostics = issues });
                }
                else
                {
                    results.Add(result);
                }
            }
            if (file is FileWithPendingLoops loops)
            {
                (pendingLoops ??= ImmutableArray.CreateBuilder<DeclarationInfo>()).AddRange(loops.Plans);
            }
        }
        return new(
            results.ToImmutable(),
            pendingLoops is null ? null : new(new(pendingLoops.ToImmutable()), new(compilation, this)));
    }

    // A call that can mean several steps needs every declaration first. Only the files with such a call are read twice.
    private void BindOverloads(
        CSharpCompilation compilation,
        FileInspection[] files,
        FactoryUsingResolver usingResolver,
        CancellationToken cancellationToken)
    {
        var inspections = files.SelectMany(static file => file.Results).ToArray();
        // A step gets no factory while its body has an error, and a body is not part of the declaration surface.
        var rejected = new EquatableArray<StepIdentityInfo>(
            inspections
                .Where(static item => item.InvalidContract is not null)
                .Select(static item => item.InvalidContract!.Identity));
        var factories = _factories.GetOrAdd(
            rejected,
            _ =>
                FactoryDeclarations.Create(
                    inspections
                        .Where(static item => item.Declaration is not null)
                        .Select(static item => item.Declaration!),
                    (CSharpParseOptions)compilation.SyntaxTrees[0].Options,
                    cancellationToken));
        var binder = new OverloadBinder(compilation, factories);
        Dictionary<SyntaxTree, ImmutableArray<int>>? recovered = null;
        for (var i = 0; i < files.Length; i++)
        {
            var tree = compilation.SyntaxTrees[i];
            if (files[i].HasOverloads && files[i].Factories != factories)
            {
                var file = InspectFile(compilation, tree, usingResolver, binder, cancellationToken) with
                {
                    HasOverloads = true,
                    Factories = factories
                };
                files[i] = Remember(tree, file);
            }
            if (!files[i].RecoveredMethods.IsEmpty)
            {
                (recovered ??= []).Add(tree, files[i].RecoveredMethods);
            }
        }
        if (recovered is not null)
        {
            _recoveries.GetValue(compilation, _ => new(binder.CompilationWithFactories, recovered));
        }
    }

    private FileInspection Remember(SyntaxTree tree, FileInspection file)
    {
        if (file.HasExternalParts)
        {
            return file;
        }

        // The current inspection supplies the dependencies even when its results are equal.
        if (equivalentTrees.TryGetValue(tree, out var originalTree)
            && _files.TryGetValue(originalTree, out var originalFile)
            && file.Results.AsSpan().SequenceEqual(originalFile.Results.AsSpan()))
        {
            file = file with { Results = originalFile.Results };
        }

        // Another fork may publish between these calls. Each reader checks its own dependencies.
        _files.Remove(tree);
        _files.GetValue(tree, _ => file);
        return file;
    }

    /// <summary>
    /// Reuses a completed semantic input only for the same authored tree and equivalent linked record.
    /// </summary>
    public PlanNodeSemanticInput GetPlanInput(Compilation compilation, RecordGenerationInfo record)
    {
        var source = record.Authored!;
        var tree = PlanNodeSemanticInspector.FindUniqueTree(compilation, source.OriginalPath ?? source.Path);
        if (tree is null)
        {
            return new(compilation, record);
        }

        // This cache belongs to one declaration surface, so competing declarations,
        // imports, reference changes and options changes cannot reuse these entries.
        var byMethod = _plans.GetOrCreateValue(tree);
        if (byMethod.TryGetValue(source.Start, out var existing) && existing.Record == record)
        {
            return existing;
        }

        var input =
            _recoveries.TryGetValue(compilation, out var recovery)
            && recovery.Methods.TryGetValue(tree, out var methods)
            && methods.Contains(source.Start)
                ? recovery.Compilation
                : compilation;
        // Keep one completed version per site, including when a driver forks.
        return new(input, record) { Remember = read => byMethod[source.Start] = read };
    }

    private FileInspection InspectFile(
        CSharpCompilation compilation,
        SyntaxTree tree,
        FactoryUsingResolver usingResolver,
        OverloadBinder overloads,
        CancellationToken cancellationToken)
    {
        SemanticModel? model = null;
        ImmutableArray<InspectionInfo>.Builder? results = null;
        ImmutableArray<DeclarationInfo>.Builder? pendingLoops = null;
        var inspector = new DeclarationInspector(usingResolver, overloads);
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        overloads.RecoveredMethods?.Clear();
        foreach (var syntax in DeclarationInspector.FindCandidates(tree.GetRoot(cancellationToken)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            model ??= compilation.GetSemanticModel(tree);
            if (inspector.TryHandle(symbols, syntax, model, cancellationToken, out var info))
            {
                var inspection = (InspectionInfo)info!;
                (results ??= ImmutableArray.CreateBuilder<InspectionInfo>()).Add(inspection);
                if (inspection.Declaration is { Body.HasUnresolvedTypes: true } plan)
                {
                    (pendingLoops ??= ImmutableArray.CreateBuilder<DeclarationInfo>()).Add(plan);
                }
                foreach (var method in inspection.PrivateCompositions)
                {
                    if (method.Body?.HasUnresolvedTypes == true)
                    {
                        (pendingLoops ??= ImmutableArray.CreateBuilder<DeclarationInfo>()).Add(method);
                    }
                }
            }
        }

        var dependencyTrees = inspector
            .Dependencies?.Select(static tree => new WeakReference<SyntaxTree>(tree))
            .ToImmutableArray();
        var inspected = results?.ToImmutable() ?? [];
        var dependencies = dependencyTrees ?? [];
        var file = pendingLoops is null
            ? new FileInspection(inspected, inspector.HasExternalParts, dependencies)
            : new FileWithPendingLoops(inspected, inspector.HasExternalParts, dependencies, pendingLoops.ToImmutable());
        return overloads.NeedsDeclarations || overloads.RecoveredMethods is { Count: > 0 }
            ? file with
            {
                HasOverloads = overloads.NeedsDeclarations,
                RecoveredMethods = overloads.RecoveredMethods is { } methods ? [.. methods] : []
            }
            : file;
    }

    internal readonly record struct InspectionBatch(
        ImmutableArray<InspectionInfo> Declarations,
        ForEachAnalysisInput? ForEach);

    private sealed record FactoryRecovery(Compilation Compilation, Dictionary<SyntaxTree, ImmutableArray<int>> Methods);

    private sealed record FileWithPendingLoops(
        ImmutableArray<InspectionInfo> Results,
        bool HasExternalParts,
        ImmutableArray<WeakReference<SyntaxTree>> Dependencies,
        ImmutableArray<DeclarationInfo> Plans) : FileInspection(Results, HasExternalParts, Dependencies);

    private record FileInspection(
        ImmutableArray<InspectionInfo> Results,
        bool HasExternalParts,
        ImmutableArray<WeakReference<SyntaxTree>> Dependencies)
    {
        public bool HasOverloads { get; init; }

        public ImmutableArray<int> RecoveredMethods { get; init; } = [];

        /// <summary>
        /// The factories that the overloaded calls were bound against.
        /// </summary>
        public FactoryDeclarations? Factories { get; init; }

        public bool HasCurrentDependencies(Compilation compilation)
        {
            foreach (var dependency in Dependencies)
            {
                if (!dependency.TryGetTarget(out var tree) || !compilation.ContainsSyntaxTree(tree))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
